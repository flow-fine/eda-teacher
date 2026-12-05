import assert from 'node:assert/strict';
import http from 'node:http';
import { spawn } from 'node:child_process';
import { randomUUID } from 'node:crypto';
import { once } from 'node:events';
import { readFile, writeFile, rename, mkdir, rmdir, unlink } from 'node:fs/promises';
import path from 'node:path';
import os from 'node:os';
import { setTimeout as delay } from 'node:timers/promises';

const exe=path.resolve(process.argv[2] || 'dist/EDA 小老师/启动 EDA 小老师.exe');
const id=randomUUID().replaceAll('-','');
const dir=path.join(os.tmpdir(),'EdaTeacher','test-'+id);
const launch=path.join(dir,'launch.txt'), config=path.join(dir,'settings.json');
const marker='test-'+randomUUID();
let child, origin, headers, last, count=0, response=200, body, redirect, stall=false;
const mock=http.createServer(async(req,res)=>{
  let raw=''; for await(const b of req) raw+=b;
  last={url:req.url, auth:req.headers.authorization, data:JSON.parse(raw)}; count++;
  if(stall) return;
  res.writeHead(response,redirect ? {Location:redirect} : {'Content-Type':'application/json'});
  res.end(typeof body==='string' ? body : JSON.stringify(body));
});
mock.listen(0,'127.0.0.1'); await once(mock,'listening');
const baseUrl='http://127.0.0.1:'+mock.address().port+'/custom/v1';
let draft={baseUrl:baseUrl+'/',model:'fixture-model',keyMode:'replace',key:marker};
const okReply={model:'fixture-return',choices:[{message:{content:'本地测试回复'}}]};
body=okReply;
function start(){return spawn(exe,['--smoke',id],{windowsHide:true,stdio:'ignore'});}
async function enter(previous=''){
  let url='';
  for(let i=0;i<150;i++){
    try{url=await readFile(launch,'utf8');}catch{}
    if(url && url!==previous)break;
    await delay(100);
  }
  assert.ok(url && url!==previous,'startup timeout');
  const u=new URL(url); origin=u.origin;
  let r=await fetch(origin+'/session',{method:'POST',headers:{origin,'content-type':'application/json'},body:JSON.stringify({value:u.hash.slice(1)})});
  assert.equal(r.status,200,'session exchange');
  headers={origin,'content-type':'application/json',cookie:r.headers.get('set-cookie').split(';')[0],'x-eda-session':(await r.json()).token};
  return url;
}
async function api(name,data,expected=200,h=headers){
  const r=await fetch(origin+'/api/'+name,{method:data===undefined?'GET':'POST',headers:h,body:data===undefined?undefined:JSON.stringify(data)});
  const result=await r.text(); assert.equal(r.status,expected,name+' '+result.replaceAll(marker,'[marker]'));
  return result ? JSON.parse(result) : {};
}
async function exitApp(){const end=once(child,'exit'); await api('exit',{}); await end;}
try{
  child=start(); let url=await enter();
  assert.match(await (await fetch(origin)).text(),/模型设置/);
  for(const file of ['app.js','app.css','icon.png']) assert.equal((await fetch(origin+'/'+file)).status,200);
  assert.equal((await fetch(origin+'/api/settings')).status,403);
  await api('save',draft,403,{...headers,origin:'https://example.invalid'});
  console.log('PASS page, assets and session checks');
  const second=start(); assert.equal((await once(second,'exit'))[0],0); const earlier=origin;
  url=await enter(url); assert.equal(origin,earlier);
  const r=await api('test',draft); assert.equal(r.reply,'本地测试回复'); assert.equal(r.requestedModel,draft.model); assert.equal(r.returnedModel,'fixture-return');
  assert.equal(last.url,'/custom/v1/chat/completions'); assert.equal(last.auth,'Bearer '+marker);
  assert.deepEqual(last.data,{model:draft.model,messages:[{role:'user',content:'你好，请用一句中文问候我。'}],stream:false});
  assert.equal((await api('settings')).baseUrl,'');
  console.log('PASS duplicate launch, exact payload, draft isolation');
  await api('save',draft); assert.ok(!(await readFile(config,'utf8')).includes(marker));
  await exitApp(); child=start(); url=await enter(url);
  let view=await api('settings'); assert.equal(view.hasCredential,true); assert.ok(!JSON.stringify(view).includes(marker));
  const keep={...draft,keyMode:'keep',key:null};
  await api('test',keep); assert.equal(last.auth,'Bearer '+marker);
  const before=count; await api('test',{...keep,baseUrl:baseUrl+'/other'},400); assert.equal(count,before);
  await api('save',{...draft,key:marker+'2'}); await api('test',keep); assert.equal(last.auth,'Bearer '+marker+'2');
  await api('save',{...draft,keyMode:'none',key:null}); assert.equal((await api('settings')).hasCredential,false);
  draft={...draft,keyMode:'none',key:null};
  await api('test',draft); assert.equal(last.auth,undefined);
  console.log('PASS Windows vault save, restart, replace, clear, changed address');
  for(const [status,payload,match] of [[401,{},'鉴权'],[403,{},'访问'],[404,{error:{code:'model_not_found'}},'模型不可用'],[404,{},'路径'],[429,{},'额度'],[503,{},'服务端'],[200,'<html>','格式'],[200,{choices:[{message:{content:' '}}]},'文本'],[307,{},'跳转']]){
    response=status; body=payload; redirect=status===307 ? baseUrl+'/redirect' : null;
    const n=count; const result=await api('test',draft,400); assert.ok(result.error.includes(match)); assert.equal(count,n+1);
  }
  redirect=null;response=200;body=okReply;
  await api('test',{...draft,baseUrl:'not a URL'},400);
  await api('test',{...draft,baseUrl:'http://127.0.0.1:1'},400);
  stall=true; assert.match((await api('test',draft,400)).error,/超时/); stall=false;
  console.log('PASS 12 error cases and single request');
  await writeFile(config,'{','utf8'); await api('settings',undefined,400); await api('save',draft);
  const backup=config+'.bak'; await rename(config,backup); await mkdir(config);
  try{await api('save',{...draft,keyMode:'replace',key:marker},500);}finally{await rmdir(config);await rename(backup,config);}
  await api('test',draft); await exitApp(); await assert.rejects(fetch(origin));
  console.log('PASS config recovery, failed save, exit and port release');
  if(process.argv.includes('--browser')){
    await unlink(config); child=start(); url=await enter(url);
    const again=start(); await once(again,'exit');
    let fresh=url;
    for(let i=0;i<60 && fresh===url;i++){await delay(100);fresh=await readFile(launch,'utf8');}
    assert.notEqual(fresh,url);
    const {browserTest}=await import('./browser.mjs');await browserTest(fresh,baseUrl,dir);
    await exitApp();
  }
}finally{
  if(child && child.exitCode===null) child.kill();
  mock.closeAllConnections();mock.close();
  await unlink(launch).catch(()=>{});
}

