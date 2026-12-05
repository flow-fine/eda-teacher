using System.Net;
using System.Text.Json;

record Draft(string BaseUrl, string Model, string KeyMode, string? Key);
record Saved(string BaseUrl = "", string Model = "", string? Credential = null);
sealed class InputError(string message) : Exception(message);

static class Endpoint
{
    public static string Normalize(string? value)
    {
        var raw = value?.Trim() ?? "";
        if (raw.Length > 2048 || raw.IndexOfAny(['?', '#', '@', '\\']) >= 0 ||
            !Uri.TryCreate(raw, UriKind.Absolute, out var u) ||
            (u.Scheme != "https" && !(u.Scheme == "http" && (u.Host == "localhost" ||
            (IPAddress.TryParse(u.IdnHost, out var ip) && IPAddress.IsLoopback(ip))))))
            throw new InputError("请输入 HTTPS 服务根地址。本机服务也可以使用环回 HTTP 地址。");
        return u.AbsoluteUri.TrimEnd('/');
    }
}

sealed class Settings(string directory, Vault vault)
{
    readonly string file = Path.Combine(directory, "settings.json");
    readonly object gate = new();

    Saved Read()
    {
        if (!File.Exists(file)) return new();
        try
        {
            var s = JsonSerializer.Deserialize<Saved>(File.ReadAllBytes(file));
            if (s == null || Endpoint.Normalize(s.BaseUrl) != s.BaseUrl || string.IsNullOrWhiteSpace(s.Model)
                || (s.Credential != null && !Guid.TryParseExact(s.Credential, "N", out _))) throw new JsonException();
            return s;
        }
        catch (Exception e) when (e is JsonException or InputError)
        {
            throw new InputError("设置文件损坏。请用本次输入重新保存。");
        }
    }

    public object View()
    {
        lock (gate)
        {
            var s = Read();
            return new { s.BaseUrl, s.Model, hasCredential = s.Credential != null && vault.Get(s.Credential) != null };
        }
    }

    public void Recover()
    {
        lock (gate)
        {
            var keep = Read().Credential;
            foreach (var id in vault.Ids()) if (id != keep) vault.Remove(id);
        }
    }

    public (string Url, string Model, string? Key) Resolve(Draft d)
    {
        lock (gate)
        {
            var url = Endpoint.Normalize(d.BaseUrl);
            var model = d.Model?.Trim();
            if (string.IsNullOrWhiteSpace(model) || model.Length > 512 || model.Any(char.IsControl))
                throw new InputError("请输入有效的模型 ID。");
            string? key = null;
            switch (d.KeyMode)
            {
                case "replace":
                    key = d.Key?.Trim();
                    if (string.IsNullOrEmpty(key) || key.Length > 1200 || key.Any(c => c < 33 || c > 126))
                        throw new InputError("请重新输入有效的 API Key。");
                    break;
                case "keep":
                    var saved = Read();
                    if (saved.BaseUrl != url || saved.Credential == null || (key = vault.Get(saved.Credential)) == null)
                        throw new InputError("该地址没有可沿用的密钥，请重新填写或选择免密。");
                    break;
                case "none": break;
                default: throw new InputError("请选择密钥处理方式。");
            }
            return (url, model, key);
        }
    }

    public void Save(Draft d)
    {
        lock (gate)
        {
            var (url, model, key) = Resolve(d);
            Saved old;
            try { old = Read(); } catch (InputError) { old = new(); }
            string? id = d.KeyMode == "keep" ? old.Credential : null;
            Directory.CreateDirectory(directory);
            var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                if (d.KeyMode == "replace")
                {
                    id = Guid.NewGuid().ToString("N");
                    vault.Put(id, key!);
                }
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    JsonSerializer.Serialize(stream, new Saved(url, model, id));
                    stream.Flush(true);
                }
                File.Move(temp, file, true);
            }
            catch
            {
                if (id != null && d.KeyMode == "replace") vault.Remove(id);
                throw;
            }
            finally { File.Delete(temp); }
            if (old.Credential != null && old.Credential != id) vault.Remove(old.Credential);
        }
    }
}
