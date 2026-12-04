import {execFileSync} from 'node:child_process';
import {readFileSync} from 'node:fs';
import {join} from 'node:path';
import assert from 'node:assert/strict';
import {repoRoot,parseDevices,selectDevice} from '../mobile.mjs';

// Read/control only the authorised foreground local Debug app. No phone captures.
export async function withPixelDebug(run) {
 const binary=join(process.env.LOCALAPPDATA,'Android/Sdk/platform-tools/adb.exe');
 const exec=args=>execFileSync(binary,args,{encoding:'utf8',windowsHide:true,timeout:10000}).trim();
 const device=selectDevice(parseDevices(exec(['devices','-l']))),adb=args=>exec(['-s',device.id,...args]);
 const appId=/<ApplicationId>([^<]+)<\/ApplicationId>/.exec(readFileSync(join(repoRoot,'Parrot.Mobile/Parrot.Mobile.csproj'),'utf8'))[1];
 const foreground=()=>adb(['shell','dumpsys','activity','activities']).split('\n').find(line=>/mResumedActivity|topResumedActivity/.test(line))??'';
 assert.ok(foreground().includes(appId),'Open yára on the unlocked Pixel.');
 assert.match(adb(['shell','dumpsys','package',appId]),/\bDEBUGGABLE\b/);
 const pid=adb(['shell','pidof',appId]);assert.match(pid,/^\d+$/);
 const port=adb(['forward','tcp:0',`localabstract:webview_devtools_remote_${pid}`]);let socket;const pending=new Map();
 try {
  const targets=await(await fetch(`http://127.0.0.1:${port}/json/list`,{signal:AbortSignal.timeout(10000)})).json();
  const target=targets.find(t=>t.type==='page'&&/^https:\/\/0\.0\.0\.[01](?:[/:]|$)/.test(t.url));assert.ok(target);
  socket=new WebSocket(target.webSocketDebuggerUrl);
  await new Promise((resolve,reject)=>{const timer=setTimeout(()=>reject(new Error('Debug WebView did not connect.')),10000);socket.onopen=()=>{clearTimeout(timer);resolve();};socket.onerror=reject;});
  let id=0;socket.onmessage=event=>{const message=JSON.parse(event.data),task=pending.get(message.id);if(!task)return;pending.delete(message.id);clearTimeout(task.timer);message.error?task.reject(new Error(JSON.stringify(message.error))):task.resolve(message.result);};
  const call=(method,params={})=>new Promise((resolve,reject)=>{const request=++id,timer=setTimeout(()=>{pending.delete(request);reject(new Error(`${method} timed out`));},10000);pending.set(request,{resolve,reject,timer});socket.send(JSON.stringify({id:request,method,params}));});
  const evaluate=async expression=>{const r=await call('Runtime.evaluate',{expression,returnByValue:true,awaitPromise:true,userGesture:true});if(r.exceptionDetails)throw new Error(r.exceptionDetails.text);return r.result.value;};
  const wait=async expression=>{for(let i=0;i<80;i++){if(await evaluate(expression))return;await new Promise(resolve=>setTimeout(resolve,100));}throw new Error(`App did not reach ${expression}`);};
  const click=async selector=>{await wait(`!!document.querySelector(${JSON.stringify(selector)})`);await evaluate(`document.querySelector(${JSON.stringify(selector)}).click()`);};
  await run({adb,appId,device,foreground,call,evaluate,wait,click});
 }finally{for(const task of pending.values())clearTimeout(task.timer);socket?.close();adb(['forward','--remove',`tcp:${port}`]);}
}
