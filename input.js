'use strict';
let blockClick=false;
const cancelled=()=>tr('Canceled. No changes.','Cancelado. Sin cambios.');
const pick=a=>a?.closest?.('[data-cmd]');
const request=(type,data={})=>{closePanel(false);commitDemo({type,...data})};
function successText(a){
  const messages={
    activate:tr('Window activated.','Ventana activada.'),move:tr('Moved to ','Movida a ')+space(state.desk).name,
    carry:tr('Moved to ','Movida a ')+space(state.desk).name,send:tr('Moved to ','Movida a ')+screen(a.dest),
    switch:space(state.desk).name,create:tr('Created ','Creado: ')+space(state.desk).name,
    removeDesk:tr('Desktop closed. Windows kept.','Escritorio cerrado. Se conservaron las ventanas.'),
    reorder:tr('Desktop order updated.','Orden actualizado.'),rename:tr('Local name saved.','Nombre local guardado.'),
    close:tr('Window closed.','Ventana cerrada.'),minimize:tr('Window minimized.','Ventana minimizada.'),
    prefs:tr('Saved for this demo.','Guardado en esta demo.'),icon:tr('Icon moved.','Icono movido.'),
    fileTarget:tr('Now drop the file in the app.','Ahora suelta el archivo en la aplicación.'),
    drop:tr('Brief.txt delivered in the simulation.','Brief.txt entregado en la simulación.'),
  };
  return messages[a.type]||tr('Done.','Listo.');
}
function commitDemo(a){
  clearTimeout(feedbackTimer);
  const error=reason(a);
  if(error){notify(error,true);return}
  confirmAction(a);
  state.result={msg:successText(a)};
  if(a.type==='rename'&&a.dest){
    commitDemo({type:'switch',dest:a.dest});return;
  }
  if(a.type==='prefs'&&panel.open&&panelState.type==='settings'){
    const old=$('prefRows').scrollTop;const msg=state.result;
    state.result=null;render();settingsScroll=old;paintPanel();panelFeedback(msg.msg,msg.error);
    const field=Object.keys(a.changes)[0];
    const el=panel.querySelector(`[data-field="${field}"]`)||panel.querySelector(`[data-cmd="record:${field}"]`)||panel.querySelector('nav .on')||$('prefSearch');
    el.focus({preventScroll:true});el.scrollIntoView({block:'nearest'});
    return;
  }
  if(a.type==='drop')state.result.msg+=` · ${win(state.active)?.title}`;
  const deskTarget=['switch','reorder','removeDesk','rename','create'].includes(a.type);
  const focus=deskTarget?'desk:'+(space(a.id)?a.id:state.desk):a.type==='icon'?'icon:'+a.id:state.mode==='window'&&state.showingFile?'drop':state.mode==='window'?'overview':selectedCmd();
  render(focus);
  const result=state.result;
  feedbackTimer=setTimeout(()=>{if(state.result===result){state.result=null;feedback()}},3200);
}
function save(changes){
  commitDemo({type:'prefs',changes});
}
function back(){
  if(peekId){unpeek();return}
  if(drag){endDrag(null,true);return}
  if(panel.open){
    if(settingRecord){
      const field=settingRecord;settingRecord='';paintPanel();
      panel.querySelector(`[data-cmd="record:${field}"]`)?.focus();
      panelFeedback(cancelled());return;
    }
    if(panelState.type==='settings'&&panelState.filter){panelState.filter='';paintPanel();return}
    if(panelState.type==='resetPrefs'){show('settings');panel.querySelector('[data-cmd=resetPrefs]')?.focus();return}
    closePanel();return;
  }
  if(activeIcon){activeIcon='';render(selectedCmd());return}
  state.result=null;
  if(state.showingFile){overview();render(selectedCmd());notify(cancelled());return}
  if(state.query){state.query='';render('search');return}
  if(state.mode!=='overview'||state.group){overview();render(selectedCmd());return}
  state.mode=state.active?'window':'desktop';render('overview');
}
function addWindow(kind,display=state.display){
  if(state.showingFile)return;
  const w=newWindow(state,kind,display);
  state.active=w.id;state.display=display;overview();render('activate:'+w.id);
  return w;
}
function record(field){
  settingRecord=field;paintPanel();
  panel.querySelector(`[data-cmd="record:${field}"]`)?.focus();
  panelFeedback(tr('Press a shortcut. Esc cancels.','Pulsa un atajo. Esc cancela.'));
}
function chord(e){
  const key=e.key.length===1?e.key.toUpperCase():e.key;
  return [e.metaKey&&'Win',e.ctrlKey&&'Ctrl',e.altKey&&'Alt',e.shiftKey&&'Shift',key].filter(Boolean).join('+');
}
function handleRecording(e){
  if(e.key==='Escape'){e.preventDefault();back();return}
  if(e.key==='Tab'&&!e.ctrlKey&&!e.metaKey&&!e.altKey){back();return}
  e.preventDefault();
  if(['Control','Alt','Shift','Meta'].includes(e.key)||e.repeat)return;
  const key=chord(e),p=state.prefs;
  if((!e.ctrlKey&&!e.altKey&&!e.metaKey&&!(settingRecord==='shortcut'&&key==='F13'))||
     e.metaKey&&e.key.toLowerCase()==='l'||e.ctrlKey&&e.altKey&&e.key==='Delete'||!/^([A-Z0-9]|F([1-9]|1\d|2[0-4])|Tab|Arrow(Up|Down|Left|Right))$/i.test(e.key)){
    panelFeedback(tr('Use Ctrl, Alt or Win with a key. Reserved shortcuts cannot be used.','Combina Ctrl, Alt o Win con una tecla no reservada.'),true);return;
  }
  if(settingRecord==='secondary'&&key===p.shortcut){
    panelFeedback(tr('Shortcut already in use. Choose another.','Atajo ocupado. Elige otro.'),true);return;
  }
  const changes=settingRecord==='shortcut'?{shortcut:key,secondary:''}:{secondary:key};
  settingRecord='';save(changes);
}
function execute(command,element){
  const [cmd,id]=command.split(':'),s=state,p=panelState;
  const who=id||s.selected,w=win(who);
  if(settingRecord&&cmd!=='cancelPanel')settingRecord='';
  if(cmd!=='icon'&&cmd!=='iconMove')activeIcon='';
  switch(cmd){
    case 'cancelPanel':case 'escape':back();break;
    case 'dismiss':s.result=null;feedback();break;
    case 'clear':s.query='';s.result=null;render('search');break;
    case 'menu':case 'move':case 'preview':
      if(!w||s.showingFile)return;
      if(s.mode==='overview')select(who);
      if(cmd==='preview'&&(w.mini))return;
      show(cmd==='preview'?'zoom':cmd,who,'activate:'+who);break;
    case 'deskMenu':case 'rename':case 'removeDesk':show(cmd,id,'desk:'+id);break;
    case 'minSettings':
      s.minimizedSettings={tab:s.tab,filter:p.filter,scroll:$('prefRows').scrollTop};
      closePanel(false);drawBar();focusBack('settings');break;
    case 'settings':case 'more':case 'help':case 'reset':case 'resetPrefs':case 'display':
      show(cmd,id);break;
    case 'open':case 'activate':
      if(!w)return;
      s.selected=who;
      request(s.showingFile?'fileTarget':'activate',{id:who});break;
    case 'overview':
      closePanel(false);overview();
      s.result=null;render(selectedCmd());break;
    case 'task':request('activate',{id:who});break;
    case 'toggleDesktop':
      if(s.showingFile){back();break}
      closePanel(false);s.result=null;s.showingFile=false;s.group='';s.query='';
      if(s.mode==='desktop'){s.mode=s.active?'window':'overview'}else s.mode='desktop';
      render(s.mode==='overview'?selectedCmd():'overview');break;
    case 'expose':
      if(!w||s.showingFile)return;
      closePanel(false);s.result=null;overview(w.appKey);s.selected=w.id;render(selectedCmd());break;
    case 'close':
      if(!w||s.showingFile)return;
      request('close',{id:who});break;
    case 'minimize':request('minimize',{id:who});break;
    case 'to':case 'send':
      request(cmd==='to'?'move':'send',{id:p.id,dest:cmd==='to'?id:+id});break;
    case 'desk':
      if(id===s.desk){show('deskMenu',id);return}
      request('switch',{dest:id});break;
    case 'create':request('create',{left:id==='left'});break;
    case 'shift':request('reorder',{id:p.id,to:indexOfDesk(p.id)+Number(id)});break;
    case 'saveName':{
      const value=$('alias').value,issue=invalidName(p.id,value);
      if(issue){panelFeedback(issue,true);$('alias').focus();return}
      request('rename',{id:p.id,value,dest:id});break;
    }
    case 'confirmDesk':request('removeDesk',{id:p.id});break;
    case 'drop':if(s.showingFile&&s.mode==='window')request('drop');break;
    case 'addWindow':closePanel(false);addWindow(datasets[s.seq%datasets.length],Number(id));break;
    case 'only':{
      const all=s.prefs.displays==='all';
      request('prefs',{changes:{displays:all?'current':'all'},display:Number(id)});break;
    }
    case 'tab':
      s.tab=id;p.filter='';settingsScroll=0;paintPanel();panel.querySelector(`[data-cmd="${command}"]`).focus();break;
    case 'record':record(id);break;
    case 'preset':if(id!==s.prefs.shortcut)save({shortcut:id,secondary:''});break;
    case 'confirm':
      if(id==='resetPrefs'){show('settings');save(defaults());break}
      closePanel(false);state=initialState(s.lang);render('search');
      notify(tr('Demo reset.','Demo reiniciada.'));
      break;
    case 'lang':{
      closePanel(false);s.lang=tr('es','en');s.result=null;
      const url=new URL(location.href);
      url.searchParams.set('lang',s.lang);
      history.replaceState(null,'',url);
      render('more');break;
    }
    case 'file':
      if(!deskEnabled('files'))return;
      closePanel(false);overview();
      if(!visible().some(item=>!item.mini))newWindow(s,'files',s.display);
      s.showingFile=true;reconcile();render(selectedCmd());break;
    case 'icon':
      if(activeIcon===id||element?.matches(':focus-visible'))execute('openIcon:'+id);
      else{activeIcon=id;work.querySelectorAll('.fileIcon').forEach(b=>b.classList.toggle('picked',b===element));notify(tr('Double-click to open · Right-click for options.','Doble clic para abrir · Clic derecho para opciones.'))}
      break;
    case 'openIcon':closePanel(false);addWindow(['files','journal1','notes'][Number(id)]);break;
    case 'iconMove':request('icon',{id:p.id,slot:Number(id)});break;
  }
}
function applyField(el){
  const key=el.dataset.field;if(!key)return;
  const value=el.type==='checkbox'?el.checked:el.value;
  if(key==='delay'&&(!el.value||!el.checkValidity()||!Number.isInteger(Number(value)))){
    el.setAttribute('aria-invalid','true');el.setAttribute('aria-errormessage','panelStatus');
    panelFeedback(tr('Enter a whole number from 0 to 2147483647 ms.','Introduce un número entero entre 0 y 2147483647 ms.'),true);return;
  }
  if(key==='delay'&&el.hasAttribute('aria-invalid')){
    el.removeAttribute('aria-invalid');el.removeAttribute('aria-errormessage');panelFeedback('');
  }
  const updated=key==='dim'||key==='delay'?Number(value):value;
  if(state.prefs[key]!==updated)save({[key]:updated});
}
panel.addEventListener('change',e=>{if(e.target.dataset.field!=='delay')applyField(e.target)});
panel.addEventListener('input',e=>{if(e.target.dataset.field==='dim')e.target.nextElementSibling.textContent=e.target.value+'%'});
panel.addEventListener('cancel',e=>{e.preventDefault();back()});
panel.addEventListener('click',e=>{
  if(e.target===panel){
    const r=panel.getBoundingClientRect();if(e.clientX<r.left||e.clientX>r.right||e.clientY<r.top||e.clientY>r.bottom)back();
  }
});
document.addEventListener('click',e=>{
  if(blockClick&&e.detail){e.preventDefault();return}
  const button=pick(e.target);
  if(button){execute(button.dataset.cmd,button);return}
  if(!panel.open&&(e.target===work||e.target.classList.contains('overview'))&&state.mode==='overview')back();
});
function context(el){
  if(panel.open||state.showingFile)return false;
  const w=el.closest('[data-win]'),d=el.closest('[data-desk]'),icon=el.closest('.fileIcon');
  if(w){execute('menu:'+w.dataset.win);return true}
  if(d){execute('deskMenu:'+d.dataset.desk);return true}
  if(icon){show('icon',icon.dataset.cmd.split(':')[1]);return true}
  return false;
}
work.addEventListener('contextmenu',e=>{if(context(e.target))e.preventDefault()});
work.addEventListener('auxclick',e=>{const item=e.target.closest('[data-win]');if(e.button===1&&item){e.preventDefault();execute('close:'+item.dataset.win)}});
work.addEventListener('focusin',e=>{const w=e.target.closest('[data-win]');if(w&&w.dataset.win!==state.selected)select(w.dataset.win)});
work.addEventListener('pointerover',e=>{
  const w=e.target.closest('[data-win]');if(w&&!drag&&!peekId&&e.pointerType==='mouse')hoverId=w.dataset.win;
});
work.addEventListener('pointerout',e=>{if(!e.relatedTarget?.closest?.('[data-win]'))hoverId=''});
function unpeek(){peekId='';$('peek').hidden=true;$('peek').replaceChildren()}
function peek(id){
  const w=win(id);if(!w||w.mini||state.query||state.showingFile)return;
  peekId=id;$('peek').innerHTML=`<img alt="${esc(w.title)}" src="${art(w.kind)}"><strong>${esc(titleOf(w))}</strong>`;$('peek').hidden=false;
}
function navigate(key,reverse){
  const all=[...work.querySelectorAll('[data-win]')];if(!all.length)return;
  let i=all.findIndex(x=>x.dataset.win===state.selected);
  if(i<0)i=0;
  let next;
  if(key==='Tab')next=all[(i+(reverse?-1:1)+all.length)%all.length];
  else{
    const center=x=>{const b=x.getBoundingClientRect();return [b.left+b.width/2,b.top+b.height/2]};
    const [cx,cy]=center(all[i]),vert=key==='ArrowDown'||key==='ArrowUp',sign=key==='ArrowLeft'||key==='ArrowUp'?-1:1;
    let dist=Infinity;
    for(const a of all){
      const [x,y]=center(a),fwd=sign*(vert?y-cy:x-cx),side=Math.abs(vert?x-cx:y-cy);
      if(fwd<5)continue;
      const d=fwd+side*1.72;if(d<dist){next=a;dist=d}
    }
  }
  if(next){const hold=!!peekId;unpeek();select(next.dataset.win,true);if(hold)peek(state.selected)}
}
document.addEventListener('keydown',e=>{
  if(e.isComposing||e.keyCode===229)return;
  const k=e.key,target=e.target, cmd=target.dataset?.cmd||'',s=state;
  if(panel.open){
    if(settingRecord){handleRecording(e);return}
    if(k==='Escape')return;
    if(k==='Enter'&&target.id==='alias'){e.preventDefault();execute('saveName')}
    if(k==='Enter'&&target.dataset.field==='delay'){e.preventDefault();applyField(target)}
    if((k==='ArrowDown'||k==='ArrowUp')&&!target.matches('input,select')){
      const els=[...panel.querySelectorAll('.menu button:enabled')];
      if(els.length){e.preventDefault();els[(els.indexOf(target)+(k==='ArrowDown'?1:-1)+els.length)%els.length].focus()}
    }
    if(e.ctrlKey&&k.toLowerCase()==='k'&&$('prefSearch')){e.preventDefault();$('prefSearch').focus();$('prefSearch').select()}
    return;
  }
  if(k==='Escape'){e.preventDefault();if(!e.repeat)back();return}
  if(target.closest('a'))return;
  if(drag){
    if(drag.kind==='window'&&railOn()&&!s.query&&e.ctrlKey&&['ArrowLeft','ArrowRight'].includes(k)){
      e.preventDefault();if(e.repeat)return;
      const at=indexOfDesk(drag.carry||s.desk),to=s.desks[at+(k==='ArrowLeft'?-1:1)];
      if(!to){drag.invalid=true;notify(tr('End of the desktop list. Release to cancel.','Fin de la lista. Suelta para cancelar.'),true);return}
      drag.carry=to.id;drag.started=true;drag.invalid=false;showGhost(drag.x,drag.y);
      notify(tr('Release on the original display to move to ','Suelta en la pantalla original para mover a ')+to.name);
    }
    return;
  }
  const desk=target.closest('[data-desk]')?.dataset.desk;
  if(k==='F6'&&railOn()){e.preventDefault();focusBack(desk?selectedCmd():'desk:'+s.desk);return}
  if(k==='F2'&&railOn()){e.preventDefault();show('rename',desk||s.desk);return}
  if(k==='ContextMenu'||k==='F10'&&e.shiftKey){
    e.preventDefault();if(!context(target)&&current()&&s.mode==='overview'&&!s.showingFile)execute('menu:'+s.selected);return
  }
  if(desk&&k==='Enter'){
    e.preventDefault();if(!e.repeat)enterArm=cmd;return;
  }
  if(desk&&['ArrowLeft','ArrowRight'].includes(k)){
    e.preventDefault();const to=s.desks[indexOfDesk(desk)+(k==='ArrowLeft'?-1:1)];if(to)focusBack('desk:'+to.id);return;
  }
  if(k==='?'&&!target.matches('input')){e.preventDefault();show('help');return}
  if(e.altKey&&k.toLowerCase()==='s'&&!s.showingFile){e.preventDefault();execute('toggleDesktop');return}
  if(e.altKey&&k.toLowerCase()==='m'&&s.mode==='overview'){e.preventDefault();execute('move');return}
  if(chord(e)===s.prefs.shortcut||chord(e)===appShortcut()){
    e.preventDefault();if(e.repeat)return;
    const secondary=chord(e)===appShortcut();
    if(secondary&&s.group)execute('open');
    else if(secondary&&s.mode!=='desktop')execute('expose:'+(s.mode==='window'?s.active:hoverId||s.selected));
    else execute(s.mode==='overview'?'open':s.mode==='desktop'?'toggleDesktop':'overview');
    return;
  }
  if(s.mode!=='overview'||e.metaKey||e.altKey||e.ctrlKey)return;
  if(target.id==='search'&&k==='Enter'){e.preventDefault();execute('open');return}
  if(k.startsWith('Arrow')&&!desk&&!(target.id==='search'&&s.query&&['ArrowLeft','ArrowRight'].includes(k))){
    e.preventDefault();navigate(k,e.shiftKey);return;
  }
  if(k==='Tab'&&cmd.startsWith('activate:')&&!s.showingFile){
    const ordered=[...work.querySelectorAll('.target')];
    if(peekId||(!e.shiftKey&&target!==ordered.at(-1))||(e.shiftKey&&target!==ordered[0])){e.preventDefault();navigate(k,e.shiftKey);return}
  }
  if(k===' '&&!s.query&&!s.showingFile&&target.id!=='search'&&(cmd.startsWith('activate:')||!cmd)&&current()&&!current().mini){
    e.preventDefault();if(!e.repeat)peek(s.selected);return;
  }
  if(k==='Enter'&&!cmd){e.preventDefault();execute('open');return}
  if(!s.showingFile&&k==='/'&&target.id!=='search'){e.preventDefault();focusBack('search');$('search').select();return}
  if(!s.showingFile&&k.length===1&&k!==' '&&!target.matches('input,select')){
    e.preventDefault();const field=$('search');field.focus();field.value+=k;field.dispatchEvent(new Event('input'));
  }
});
document.addEventListener('keyup',e=>{
  if(e.key===' ')unpeek();
  if(e.key==='Enter'&&enterArm){
    const cmd=enterArm;enterArm='';
    if(!panel.open&&e.target.dataset.cmd===cmd&&e.target===document.activeElement){e.preventDefault();execute(cmd)}
  }
});
document.addEventListener('focusout',()=>{enterArm=''});
function startDrag(e){
  if(e.button!==0||!e.isPrimary||panel.open||state.showingFile||peekId)return;
  const item=e.target.closest('.tile .target,.deskPic,.fileIcon');if(!item||e.pointerType==='touch'&&item.matches('.deskPic'))return;
  const [type,id]=item.dataset.cmd.split(':'),kind=type==='desk'?'desk':type==='icon'?'icon':'window';
  if(kind==='window')select(id);
  drag={node:item,kind,id,x:e.clientX,y:e.clientY,pointer:e.pointerId,started:false,display:win(id)?.display};
}
work.addEventListener('pointerdown',startDrag);
function showGhost(x,y){
  const g=$('ghost'),d=drag;if(!d)return;
  if(g.hidden){
    g.innerHTML=d.kind==='window'?`<img src="${art(win(d.id).kind)}" alt="">`:`<span>${esc(d.kind==='desk'?space(d.id).name:d.node.textContent)}</span>`;
    g.hidden=false;d.node.classList.add('dragSource');document.body.classList.add('dragging');document.body.classList.toggle('dragIcon',d.kind==='icon');
  }
  g.style.transform=`translate(${x+12}px,${y+12}px)`;
  work.querySelectorAll('.drop,.before,.after').forEach(el=>el.classList.remove('drop','before','after'));
  const hit=document.elementFromPoint(x,y);
  const card=hit?.closest('.deskPic')?.closest('[data-desk]'),screenEl=hit?.closest('[data-display]');
  const overRail=hit?.closest('.rail');
  g.classList.toggle('compact',!!overRail&&d.kind==='window');
  d.drop=null;
  if(d.kind==='window'){
    if(d.carry){
      if(!d.invalid&&+screenEl?.dataset.display===d.display&&d.carry!==state.desk)d.drop={type:'carry',id:d.id,dest:d.carry};
    }else if(card&&card.dataset.desk!==state.desk){
      card.classList.add('drop');d.drop={type:'move',id:d.id,dest:card.dataset.desk};
    }else if(screenEl&&+screenEl.dataset.display!==d.display){
      screenEl.classList.add('drop');d.drop={type:'send',id:d.id,dest:+screenEl.dataset.display};
    }
  }else if(d.kind==='desk'&&card&&card.dataset.desk!==d.id){
    const to=indexOfDesk(card.dataset.desk);card.classList.add(to<indexOfDesk(d.id)?'before':'after');
    d.drop={type:'reorder',id:d.id,to};
  }else if(d.kind==='icon'&&hit?.closest('.freeSlot')){
    const slot=hit.closest('.freeSlot');slot.classList.add('drop');
    d.drop={type:'icon',id:d.id,slot:+slot.dataset.slot};
  }
  const list=overRail?.querySelector('.railList');
  if(list){const b=list.getBoundingClientRect();list.scrollLeft+=x<b.left+25?-18:x>b.right-25?18:0}
}
document.addEventListener('pointermove',e=>{
  if(!drag||drag.pointer!==e.pointerId)return;
  if(!drag.started&&Math.hypot(e.clientX-drag.x,e.clientY-drag.y)>7){
    drag.started=true;drag.node.setPointerCapture(e.pointerId);
  }
  if(drag.started)showGhost(e.clientX,e.clientY);
});
function endDrag(e,cancel=false){
  if(!drag||e&&e.pointerId!==drag.pointer)return;
  if(drag.started&&e&&!cancel)showGhost(e.clientX,e.clientY);
  const d=drag;drag=null;
  if(!d.started)return;
  blockClick=true;setTimeout(()=>blockClick=false,0);
  if(d.node.hasPointerCapture(d.pointer))d.node.releasePointerCapture(d.pointer);
  $('ghost').hidden=true;$('ghost').replaceChildren();document.body.classList.remove('dragging','dragIcon');
  work.querySelectorAll('.drop,.before,.after,.dragSource').forEach(el=>el.classList.remove('drop','before','after','dragSource'));
  if(!cancel&&d.drop)commitDemo(d.drop);
  else{notify(cancelled());focusBack(d.node.dataset.cmd)}
}
document.addEventListener('pointerup',e=>endDrag(e));
document.addEventListener('pointercancel',e=>endDrag(e,true));
document.addEventListener('lostpointercapture',e=>endDrag(e,true));
window.addEventListener('resize',()=>endDrag(null,true));
window.addEventListener('blur',()=>{enterArm='';unpeek();endDrag(null,true);clearTimeout(cornerTimer);cornerTimer=null});
document.addEventListener('pointermove',e=>{
  if(state.mode==='overview'||!state.prefs.cornerOn||panel.open||e.buttons||state.showingFile)return;
  const c=state.prefs.corner,near=(c.endsWith('left')?e.clientX:innerWidth-e.clientX)<14&&(c.startsWith('Top')?e.clientY:innerHeight-e.clientY)<14;
  if(!near){clearTimeout(cornerTimer);cornerTimer=null}
  else if(!cornerTimer)cornerTimer=setTimeout(()=>{
    cornerTimer=null;
    if(!panel.open&&['desktop','window'].includes(state.mode)&&state.prefs.cornerOn)execute('overview');
  },state.prefs.delay);
});

// Deep links select only the in-memory examples, never windows on the device.
const params=new URLSearchParams(location.search);
const deskId=params.get('desk');
if(space(deskId))state.desk=deskId;
const example=visible().find(w=>w.kind===params.get('app'));
if(example)state.selected=state.active=example.id;
if(location.hash==='#window'&&example)confirmAction({type:'activate',id:example.id});
if(location.hash==='#expose')overview('Browser');
render();
if(location.hash==='#settings')show('settings','','settings');
if(location.hash==='#move')execute('move');
if(location.hash==='#search')focusCmd('search');
