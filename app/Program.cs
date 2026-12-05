using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;

var smoke = args.Length == 2 && args[0] == "--smoke" && Guid.TryParseExact(args[1],"N",out _);
var scope = smoke ? "test-" + args[1] : "desktop";
var dir = smoke ? Path.Combine(Path.GetTempPath(),"EdaTeacher",scope) :
    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"EdaTeacher");
var name = @"Local\EdaTeacher-" + WindowsIdentity.GetCurrent().User!.Value + "-" + scope;
using var reopen = new EventWaitHandle(false,EventResetMode.AutoReset,name,out var first);
if (!first) { reopen.Set(); return; }

try
{
    Directory.CreateDirectory(dir);
    var settings = new Settings(dir,new Vault("EdaTeacher/" + scope + "/"));
    try { settings.Recover(); } catch (Exception e) when (e is InputError or Win32Exception) { /* Settings page permits recovery. */ }
    var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
    builder.Configuration.Sources.Clear();
    builder.Logging.ClearProviders();
    builder.WebHost.ConfigureKestrel(o => { o.Listen(IPAddress.Loopback,0); o.Limits.MaxRequestBodySize = 16384; });
    await using var app = builder.Build();
    string origin = "", ticket = "";
    var session = Secret();
    var apiHeader = Secret();
    var cookieName = "eda-" + Secret()[..12];
    object sync = new();

    app.Use(async (ctx,next) =>
    {
        var r = ctx.Request;
        ctx.Response.Headers.CacheControl = "no-store";
        ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
        ctx.Response.Headers["Content-Security-Policy"] = "default-src 'self'; object-src 'none'; base-uri 'none'; frame-ancestors 'none'; form-action 'none'";
        ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
        bool allowed = "http://" + r.Host.Value == origin;
        if (r.Method != "GET") allowed &= r.Headers.Origin.ToString() == origin;
        if (r.Path.StartsWithSegments("/api")) allowed &= r.Cookies[cookieName] == session && r.Headers["X-Eda-Session"] == apiHeader;
        if (!allowed) { ctx.Response.StatusCode = 403; return; }
        try { await next(); }
        catch (InputError e) { await Fail(ctx,400,e.Message); }
        catch (BadHttpRequestException) { await Fail(ctx,400,"请求格式无效。"); }
        catch (Win32Exception) { await Fail(ctx,503,"Windows 凭据库不可用，请在当前用户的桌面会话中重试。"); }
        catch (Exception) { await Fail(ctx,500,"操作未完成，请检查本机存储权限后重试。"); }
    });
    var assembly = Assembly.GetExecutingAssembly();
    foreach (var (path,resource,mime) in new[] { ("/","index.html","text/html; charset=utf-8"),
        ("/app.css","app.css","text/css"),("/app.js","app.js","text/javascript"),("/icon.png","icon.png","image/png") })
        app.MapGet(path,() => Results.Stream(assembly.GetManifestResourceStream("ui/" + resource)!,mime));
    app.MapPost("/session",(Ticket t, HttpContext c) =>
    {
        lock (sync)
        {
            if (string.IsNullOrEmpty(ticket) || t.Value != ticket) return Results.StatusCode(403);
            ticket = "";
        }
        c.Response.Cookies.Append(cookieName,session,new CookieOptions { HttpOnly = true, SameSite = SameSiteMode.Strict,Path="/api", IsEssential=true });
        return Results.Ok(new { token = apiHeader });
    });
    app.MapGet("/api/settings",() => settings.View());
    app.MapPost("/api/save",(Draft d) => { settings.Save(d); return Results.Ok(settings.View()); });
    app.MapPost("/api/test",(Draft d,HttpContext ctx) => Chat.Test(settings.Resolve(d),ctx.RequestAborted));
    app.MapPost("/api/exit",(HttpContext c) =>
    {
        c.Response.OnCompleted(() => { app.Lifetime.StopApplication(); return Task.CompletedTask; });
        return Results.Ok(new { });
    });
    await app.StartAsync();
    origin = app.Urls.Single();
    void Open()
    {
        lock (sync)
        {
            ticket = Secret();
            var url = origin + "/#" + ticket;
            if (smoke) File.WriteAllText(Path.Combine(dir,"launch.txt"),url);
            else Process.Start(new ProcessStartInfo(url) { UseShellExecute=true });
        }
    }
    Open();
    var wait = ThreadPool.RegisterWaitForSingleObject(reopen,(_,_) =>
    {
        try { Open(); } catch (Exception) { Native.Notify("无法打开默认浏览器，请检查 Windows 默认浏览器设置。"); }
    },null,-1,false);
    try { await app.WaitForShutdownAsync(); } finally { wait.Unregister(null); }
}
catch (Exception e)
{
    if (smoke) File.WriteAllText(Path.Combine(dir,"failure.txt"),e.GetType().Name);
    else Native.Notify("启动失败，请检查默认浏览器、当前用户目录和本地网络权限后重试。");
    Environment.ExitCode = 1;
}
static string Secret() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
static async Task Fail(HttpContext c,int code,string message)
{
    c.Response.StatusCode = code;
    await c.Response.WriteAsJsonAsync(new { error=message });
}
record Ticket(string Value);
static class Native
{
    [DllImport("user32",CharSet=CharSet.Unicode)] static extern int MessageBoxW(IntPtr window,string text,string title,uint flags);
    internal static void Notify(string message) => MessageBoxW(IntPtr.Zero,message,"EDA 小老师",16);
}
