import { spawn } from 'node:child_process';
import { EventEmitter, once } from 'node:events';
import { mkdir, writeFile } from 'node:fs/promises';
import path from 'node:path';
import assert from 'node:assert/strict';
import { setTimeout as sleep } from 'node:timers/promises';

export async function browserTest(url,baseUrl,dir) {
  const browser=spawn(path.join(process.env['ProgramFiles(x86)'],'Microsoft/Edge/Application/msedge.exe'),
    ['--headless=new','--disable-gpu','--no-first-run','--disable-background-networking','--disable-extensions',
     '--remote-debugging-pipe','--user-data-dir='+path.join(dir,'browser'),'about:blank'],
    {windowsHide:true,stdio:['ignore','ignore','ignore','pipe','pipe']});
  const events=new EventEmitter(); let buffer='',sequence=0;
  browser.stdio[4].setEncoding('utf8').on('data',chunk=>{
    buffer+=chunk; let pos;
    while((pos=buffer.indexOf('\0'))>=0){const msg=JSON.parse(buffer.slice(0,pos));buffer=buffer.slice(pos+1);if(msg.id)events.emit(String(msg.id),msg);}
  });
  async function call(method,params={},sessionId){
    const id=++sequence;
    const reply=once(events,String(id),{signal:AbortSignal.timeout(15000)});
    browser.stdio[3].write(JSON.stringify({id,method,params,sessionId})+'\0');const [result]=await reply;
    if(result.error)throw Error(result.error.message);return result.result;
  }
  try{
    const {targetId}=await call('Target.createTarget',{url:'about:blank'});
    const {sessionId}=await call('Target.attachToTarget',{targetId,flatten:true});
    const page=(m,p)=>call(m,p,sessionId);
    const js=async expression=>(await page('Runtime.evaluate',{expression,returnByValue:true})).result.value;
    async function until(expression){for(let i=0;i<100;i++){if(await js(expression))return;await sleep(100);}throw Error('UI timeout: '+expression);}
    await page('Page.navigate',{url});await until("document.querySelector('#fields')?.disabled===false && document.querySelector('#dest').textContent==='等待有效地址'");
    await js("document.querySelector('#url').value="+JSON.stringify(baseUrl)+";document.querySelector('#model').value='fixture-model';document.querySelector('#mode').value='none';document.querySelector('#mode').dispatchEvent(new Event('input',{bubbles:true}));document.querySelector('#test').click()");
    await until("document.querySelector('#reply').textContent==='本地测试回复'");
    assert.ok((await js("document.querySelector('#meta').textContent")).includes('fixture-return'));
    await js("document.querySelector('#save').click()");
    await until("document.querySelector('#status').textContent==='设置已保存。'");
    await mkdir('evidence',{recursive:true});
    const png=await page('Page.captureScreenshot',{format:'png'});
    await writeFile('evidence/阶段01-浏览器模拟连接.png',Buffer.from(png.data,'base64'));
    console.log('PASS Edge UI test, reply, save and screenshot');
  }finally{await call('Browser.close').catch(()=>{});browser.kill();}
}

