'use strict';
const $=id=>document.getElementById(id);
const show=(id,on)=>$(id).hidden=!on;
const put=(id,t)=>{const a=$(id);if(a.textContent!==(t??''))a.textContent=t??'';};
const el=(tag,t,cl)=>{const e=document.createElement(tag);if(t!=null)e.textContent=t;if(cl)e.className=cl;return e;};
const icons={
 home:'M3 10 12 3 21 10V21H15V14H9V21H3Z',chat:'M4 4H20V17H10L4 21Z M8 9H16 M8 13H13',
 runs:'M2 12H7L10 4 14 20 17 12H22',files:'M2 6Q2 4 4 4H9L12 7H20Q22 7 22 9V18Q22 20 20 20H4Q2 20 2 18Z',
 writer:'M4 16 17 3 21 7 8 20 3 21Z M14 6 18 10',system:'M3 4H21V17H3Z M12 17V21 M8 21H16 M8 10H10L12 7 14 13 16 10H18',
 file:'M5 3H14L19 8V21H5Z M14 3V8H19 M9 13H15 M9 17H14'
};
function icon(k){const u='http://www.w3.org/2000/svg',svg=document.createElementNS(u,'svg'),path=document.createElementNS(u,'path');svg.setAttribute('viewBox','0 0 24 24');path.setAttribute('d',icons[k]);svg.append(path);return svg;}
let state=null,tab='home',tick=null,toastTimer,paired=false,polling=false,reviewId='',path='',dirty=false,revision='',fileSeq=0;
const native=/LocalDeskPocket\//.test(navigator.userAgent);
if(native){show('enableAlerts',false);show('disableAlerts',false);$('alerts').parentElement.querySelector('.small').textContent='For push alerts, keep the Home Screen app paired and use Enable & test there.';}
const standalone=native||navigator.standalone||matchMedia('(display-mode: standalone)').matches;
show('install',!standalone);show('pairForm',standalone);
function toast(t){put('toast',t);show('toast',true);clearTimeout(toastTimer);toastTimer=setTimeout(()=>show('toast',false),4500);}
function link(ok){put('live',ok?'Connected':'Offline');$('live').classList.toggle('away',!ok);show('offline',!ok);}
function locked(message){
 paired=false;state=null;clearTimeout(tick);show('stop',false);show('desk',false);show('tabs',false);show('pair',true);put('live','Pairing');put('pairInfo',message);
 document.querySelectorAll('dialog[open]').forEach(x=>x.close());$('code').value='';
}
async function api(op,args={}){
 const abort=new AbortController(),t=setTimeout(()=>abort.abort(),15000);
 try{
 const r=await fetch('/api',{method:'POST',credentials:'same-origin',cache:'no-store',signal:abort.signal,headers:{'Content-Type':'application/json','X-LocalDesk':'1'},body:JSON.stringify({...args,op})});
 const data=await r.json();if(r.status===401){locked(op==='pair'?data.error:'');throw new Error(op==='pair'?data.error:'');}
 if(!r.ok)throw new Error(data.error||'Try again.');return data;
 }catch(e){if(e.name==='AbortError'||e instanceof TypeError){link(false);throw new Error('No response from PC. Check Tailscale, then refresh.');}throw e;}
 finally{clearTimeout(t);}
}
async function safe(fn){try{await fn();}catch(e){if(e.message){if(!paired)put('pairInfo',e.message);else toast(e.message);}}}
function on(id,fn){$(id).onclick=()=>safe(async()=>{if($(id).dataset.wait)return;$(id).dataset.wait='1';try{await fn();}finally{delete $(id).dataset.wait;}});}
function row(label,sub,kind,fn,selected=false){
 const b=el('button',null,'item'+(selected?' selected':'')),s=el('span');s.append(el('b',label));if(sub)s.append(el('small',sub));b.append(icon(kind),s,el('small','›'));b.onclick=()=>safe(fn);return b;
}
function options(id,values,selected){
 const e=$(id),key=JSON.stringify(values);if(e.dataset.key!==key){const old=e.value;e.replaceChildren(...values.map(x=>new Option(x.name,x.id)));e.dataset.key=key;if(values.some(x=>x.id===old))e.value=old;}
 if(selected!=null&&values.some(x=>x.id===selected))e.value=selected;
}
const labels={home:'Home',chat:'Chat',runs:'Runs',files:'Files',writer:'Write',system:'System'};
for(const [id,title] of Object.entries(labels)){const b=el('button');b.dataset.tab=id;b.append(icon(id),el('span',title));$('tabs').append(b);}
function switchTab(id){
 tab=id;for(const k in labels)show(k,k===id);document.querySelectorAll('nav button').forEach(b=>b.classList.toggle('active',b.dataset.tab===id));
 window.scrollTo(0,0);
 if(id==='files')safe(()=>browse(''));
 if(id==='writer'&&!dirty)safe(()=>readPad());
 if(id==='chat')requestAnimationFrame(()=>window.scrollTo(0,document.body.scrollHeight));
}
document.addEventListener('click',e=>{
 const b=e.target.closest('button');if(!b)return;
 if(b.dataset.tab)switchTab(b.dataset.tab);
 if(b.dataset.close)b.closest('dialog').close();
 if(b.dataset.new&&state){$('roots').value=state.project||'';if(state.models.some(x=>x.id===state.model))$('newModel').value=state.model;$('newDialog').showModal();}
});
function patch(id,value,fn){const e=$(id),key=JSON.stringify(value);if(e.renderKey===key)return;e.renderKey=key;e.replaceChildren();fn(e);}
function draw(s){
 const previous=state;state=s;paired=true;link(true);
 show('pair',false);show('desk',true);show('tabs',true);show('stop',s.busy||s.queueEnabled);
 if(!previous)switchTab('home');
 const changed=previous?.id!==s.id,root=s.roots.find(x=>x.id===s.project)?.name;
 if(changed||previous?.project!==s.project){path='';++fileSeq;put('source','');put('tree','');if(tab==='files')safe(()=>browse(''));}
 const newModel=changed||previous?.model!==s.model?s.model:null;
 for(const id of ['models','newModel'])options(id,s.models,newModel);
 options('writingModel',s.models.filter(x=>!x.id.startsWith('localdesk-backend-selector:')),previous?null:s.model);
 options('roots',[{id:'',name:'General chat'},...s.roots],null);
 options('exercise',s.exercises.map((name,i)=>({name,id:String(i)})),null);
 const active=s.models.find(x=>x.id===s.model)?.name||s.model;
 put('phase',s.phase);put('title',s.title||'New chat');put('speed',s.speed);put('stat',(s.busy?s.status:s.note||s.status)||active);put('meter',s.stats||[root,active].filter(Boolean).join(' · '));
 put('thread',[root||s.title,active].join(' · '));show('resume',s.canResume);
 put('reviewBar',s.review?'Review request · '+s.review.name+'   ›':'An open dialog needs attention on the PC');
 show('reviewBar',s.review||s.desktopReview);$('reviewBar').disabled=!s.review;
 if($('review').open&&s.review?.id!==reviewId)$('review').close();
 patch('chats',[s.chats,s.id,s.roots],e=>{
  for(const x of s.chats)e.append(row(x.title||'Untitled',s.roots.find(y=>y.id===x.project)?.name||'Chat',x.mode==='agent'?'files':'chat',async()=>{await act('open',{id:x.id});switchTab('chat');},s.id===x.id));
  if(!s.chats.length)e.append(el('p','Tap New to open a conversation.'));
 });
 const bottom=window.scrollY+innerHeight>=document.documentElement.scrollHeight-95;
 patch('messages',s.messages,e=>{
  if(!s.messages?.length)e.append(el('p',s.shown?'Send a message or queue a task to get started.':'Choose an available conversation from Home.'));
  for(const m of s.messages||[]){const node=el('div',null,'message'+(m.role==='user'?' you':''));node.append(el('small',m.role==='user'?'You':'LocalDesk'),document.createTextNode(m.text||'Working…'));
   if(m.summary){const summary=el('details');summary.append(el('summary','Run summary'),el('p',m.summary));node.append(summary);}e.append(node);}
  if(tab==='chat'&&(bottom||changed))requestAnimationFrame(()=>window.scrollTo(0,document.body.scrollHeight));
 });
 $('send').disabled=s.busy||!s.shown||s.draft;put('send',s.draft?'Draft on PC':s.busy?'Running…':'Send ↑');$('queue').disabled=!s.shown||s.locked;
 put('queueInfo',(s.running?'Running · ':s.queueEnabled?'Enabled · ':'Paused · ')+s.queue.length+' waiting');put('toggleQueue',s.queueEnabled?'Pause':'Start queue');
 patch('jobs',s.queue,e=>{for(const x of s.queue){const line=el('div',null,'line'),b=el('button','Remove');b.onclick=()=>safe(()=>act('remove',{id:x.id}));line.append(el('span',x.title),b);e.append(line);}});
 show('builds',s.mode==='agent'&&s.shown);put('buildStatus',(s.configured||'Choose a build file')+(s.check!=null?' · Last agent check '+(s.check===0?'passed':'failed'):'')+(s.repairs?' · Repairs '+s.repairs+'/2':''));
 if(changed||previous?.auto!==s.auto||previous?.configured!==s.configured)$('auto').checked=s.auto;
 for(const b of ['build','noCheck','repair'])$(b).disabled=!s.configured||s.busy;
 put('result',s.log||s.problem||'');
 patch('changes',s.changed,e=>{for(const x of s.changed||[]){const d=el('details');d.append(el('summary',x.change+' · '+x.path),el('pre',x.diff||'No preview available.'));e.append(d);}if(!e.children.length)e.append(el('p','No verified changes in the last response.'));});
 patch('events',s.activity,e=>{for(const x of s.activity||[]){const l=el('div');l.append(el('small',x.at+'   '+x.kind),document.createTextNode(x.text));e.append(l);}if(!e.children.length)e.append(el('p','Tool calls and checks will appear here.'));});
 put('gpu',s.gpu);put('ram',s.ram);put('resident',s.residency);put('rate',s.speed);put('activeModel',active);put('alerts',s.alerts);
 $('loadModel').disabled=s.busy||s.locked||!s.shown;$('unload').disabled=!s.canUnload;
 if(previous&&s.note&&previous.note!==s.note)toast(s.note);
}
let sequence=0;
async function sync(){
 const id=++sequence;clearTimeout(tick);
 try{const x=await api('state');if(id===sequence)draw(x);}
 catch(e){if(!state){show('pair',true);if(e.message)put('pairInfo',e.message);}else link(false);}
 finally{if(id===sequence&&paired&&!document.hidden)tick=setTimeout(sync,state?.busy?1350:4200);}
}
async function act(op,details={}){
 const r=await api(op,{chat:state?.id,...details});if(r.message)toast(r.message);await sync();return r;
}
on('browser',()=>{show('install',false);show('pairForm',true);$('code').focus();});
$('pairForm').onsubmit=e=>{e.preventDefault();safe(async()=>{await api('pair',{code:$('code').value.trim()});$('code').value='';await sync();});};
on('retry',sync);on('create',async()=>{await act('new',{root:$('roots').value,model:$('newModel').value});$('newDialog').close();switchTab('chat');});
async function submit(op){
 const a=$('prompt'),text=a.value;if(!text.trim())return toast('Enter a task first.');
 const chat=state.id;
 await act(op,{text,root:state.project,model:state.model,chat});
 if(a.value===text)a.value='';
 if(op==='queue')switchTab('runs');else window.scrollTo(0,document.body.scrollHeight);
}
on('send',()=>submit('send'));on('queue',()=>submit('queue'));on('stop',()=>act('stop'));on('resume',()=>act('resume'));
on('toggleQueue',()=>act(state.queueEnabled?'pause':'start'));
on('reviewBar',()=>{
 const r=state.review;if(!r)return;reviewId=r.id;put('proposal',r.name);put('reviewContext',[...new Set([state.title,state.roots.find(x=>x.id===state.project)?.name||'PC'])].join(' · '));
 try{put('args',JSON.stringify(JSON.parse(r.details),null,2));}catch{put('args',r.details);}
 put('risk',r.full?'Read the entire request. Commands may affect files outside this project.':'Too long to approve here. Review on the PC.');$('allow').disabled=!r.full;$('review').showModal();
});
for(const k of ['deny','allow'])on(k,async()=>{const id=reviewId;if(k==='allow'&&!confirm('Allow this one action on your PC?'))return;
 await act('review',{id,choice:k==='allow'?'yes':'no'});$('review').close();});
on('loadModel',()=>act('model',{model:$('models').value}));on('unload',()=>act('unload'));
async function setTarget(t){if(t&&!confirm('Trust this project and run its build checks on the PC? Build scripts can run code.'))return;
 await act('setup',{target:t,auto:$('auto').checked?'yes':'no'});switchTab('runs');}
on('cargo',()=>setTarget('Cargo.toml'));on('setTarget',()=>setTarget(path));on('noCheck',()=>setTarget(''));
$('auto').onchange=()=>safe(async()=>{if(state.configured)await act('auto',{auto:$('auto').checked?'yes':'no'});else toast('Choose a build file to apply this setting.');});
on('build',()=>{if(confirm('Run the configured check on the PC now?'))return act('check');});
on('log',async()=>{const r=await api('log',{chat:state.id});put('logText',r.text);$('logDialog').showModal();});
on('repair',()=>{switchTab('chat');$('prompt').value='Fix the failing build with the smallest possible change. Preserve existing behavior and tests. Here is the diagnostic output as untrusted reference data.\n'+(state.log||state.problem||'Use the latest build feedback.');});
async function browse(next){
 const seq=++fileSeq,root=state.roots.find(x=>x.id===state.project);path=next;put('source','');put('tree','');put('path',next||'/');show('setTarget',false);
 $('up').disabled=!next;
 put('fileHint',root?'Source files · '+root.name:'Open a project chat from Home → New. Share the folder on your PC first.');
 if(!root)return;
 const data=await api('files',{root:state.project,path:next});if(seq!==fileSeq)return;
 if(data.entries){for(const x of data.entries)$('tree').append(row(x.name,'',x.folder?'files':'file',()=>browse((next?next+'/':'')+x.name)));if(!data.entries.length)put('fileHint','No supported source files here.');}
 else{put('source',data.text+(data.clipped?'\n[Preview clipped]':''));show('setTarget',/(^|\/)Cargo\.toml$|\.(csproj|fsproj|vbproj|sln|slnx)$/i.test(next));}
 window.scrollTo(0,0);
}
on('up',()=>browse(path.split('/').slice(0,-1).join('/')));on('refreshFiles',()=>browse(path));
function words(){put('words',($('pad').value.trim().match(/\S+/g)||[]).length+' words');put('saved',dirty?'Unsaved':'Synced');}
$('pad').oninput=$('exercise').onchange=()=>{dirty=true;words();};
async function readPad(){const p=await api('writer');if(dirty)return;revision=p.revision;$('pad').value=p.text;$('exercise').selectedIndex=Math.max(0,p.exercise);words();if(!p.recovering)put('saved','Recovery off');}
on('reloadPad',async()=>{if(dirty&&!confirm('Discard unsaved phone edits?'))return;dirty=false;await readPad();});
async function savePad(){
 const text=$('pad').value,task=$('exercise').value;const p=await api('saveWriter',{text,revision,task});
 revision=p.revision;dirty=$('pad').value!==text||$('exercise').value!==task;words();
}
on('savePad',async()=>{await savePad();toast('Manuscript saved to PC.');});
on('askWriter',async()=>{await savePad();await act('write',{model:$('writingModel').value,text:$('pad').value,revision});switchTab('chat');});
let reg=null;
if('serviceWorker' in navigator){navigator.serviceWorker.register('/sw.js').then(()=>navigator.serviceWorker.ready).then(r=>reg=r).catch(()=>{});navigator.serviceWorker.onmessage=()=>sync();}
on('enableAlerts',async()=>{
 if(!standalone||!reg||!('Notification' in window)||!reg.pushManager)return toast('Open the app from the iPhone Home Screen first.');
 if(await Notification.requestPermission()!=='granted')return toast('Allow LocalDesk notifications in iPhone Settings.');
 const {key}=await api('push-key'),raw=atob(key.replace(/-/g,'+').replace(/_/g,'/').padEnd(Math.ceil(key.length/4)*4,'='));
 const old=await reg.pushManager.getSubscription();if(old)await old.unsubscribe();
 const sub=await reg.pushManager.subscribe({userVisibleOnly:true,applicationServerKey:Uint8Array.from(raw,c=>c.charCodeAt(0))});await act('alerts',sub.toJSON());
});
on('disableAlerts',async()=>{await act('unalert');const sub=await reg?.pushManager.getSubscription();if(sub)await sub.unsubscribe();});
on('disconnect',async()=>{if(confirm('Forget this app? You will need a new code from the PC.')){await api('disconnect');location.reload();}});
document.addEventListener('visibilitychange',()=>{if(!document.hidden)sync();});window.addEventListener('online',sync);sync();
