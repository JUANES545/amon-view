'use strict';
const $=id=>document.getElementById(id);
const work=$('workspace'), panel=$('panel'),bar=$('bar'),dock=$('dock'),statusLine=$('feedback');
const tr=(en,es)=>state.lang==='es'?es:en;
const esc=v=>String(v??'').replace(/[&<>"']/g,c=>({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));
const art=name=>'assets/'+name+'.webp';
const glyphs={
  search:'M20 20l-5-5 M17 10a7 7 0 1 0-14 0 7 7 0 0 0 14 0',
  screen:'M3 4h18v13H3z M8 21h8 M12 17v4', windows:'M3 4h8v16H3z M15 4h6v6h-6z M15 14h6v6h-6z',
  options:'M4 7h6m4 0h6M4 17h11m4 0h1 M14 7a2.5 2.5 0 1 0-5 0 2.5 2.5 0 0 0 5 0 M19 17a2.5 2.5 0 1 0-5 0 2.5 2.5 0 0 0 5 0',
  settings:'M9 4l1-2h4l1 2 2 1 3 0 2 4-2 2v2l2 2-2 4-3 0-2 1-1 2h-4l-1-2-2-1H4l-2-4 2-2v-2L2 9l2-4h3z M15.5 12a3.5 3.5 0 1 0-7 0 3.5 3.5 0 0 0 7 0',
  tray:'M3 13l3-9h12l3 9v6H3z M3 13h5l2 3h4l2-3h5', down:'M6 9l6 6 6-6',left:'M15 5l-7 7 7 7',right:'M9 5l7 7-7 7',
  add:'M12 4v16M4 12h16',x:'M6 6l12 12M6 18L18 6',more:'M5 12h.1 M12 12h.1 M19 12h.1',
  move:'M12 2v20M2 12h20M9 5l3-3 3 3M5 9l-3 3 3 3M19 9l3 3-3 3M9 19l3 3 3-3',
  min:'M5 17h14', back:'M20 12H4m7-7-7 7 7 7',check:'M4 12l5 5 11-11',
  globe:'M22 12a10 10 0 1 0-20 0 10 10 0 0 0 20 0 M2 12h20 M12 2c-6 5-6 15 0 20 6-5 6-15 0-20',
  folder:'M2 19V5h8l2 3h10v11z M2 10h20',note:'M5 3h14v13l-5 5H5z M14 21v-5h5M9 8h6M9 12h4',
  music:'M9 17V6l11-3v12M9 10l11-3M9 17a3 3 0 1 0-6 0 3 3 0 0 0 6 0M20 15a3 3 0 1 0-6 0 3 3 0 0 0 6 0',
  pen:'M3 21l2-7L17 2l5 5-12 12zM14 5l5 5M5 14l5 5',code:'M7 7l-5 5 5 5M17 7l5 5-5 5M14 4l-4 16',
  term:'M4 5l7 7-7 7 M12 19h8',app:'M4 3h12v12H4z M8 19h12V7',
  expand:'M3 9V3h6m6 0h6v6m0 6v6h-6m-6 0H3v-6',
  key:'M2 5h20v14H2z M6 10h.1M10 10h.1M14 10h.1M18 10h.1M8 15h8',
  help:'M22 12a10 10 0 1 0-20 0 10 10 0 0 0 20 0 M9 9a3 3 0 1 1 5 2l-2 2v1 M12 17h.1',
  reset:'M3 11a9 9 0 1 1 3 8 M3 4v7h7',shield:'M12 2l9 4v6q-1 7-9 10-8-3-9-10V6z M8 12l3 3 5-6',
  corner:'M4 14V4h10M4 4l16 16',exit:'M10 4H4v16h6 M9 12h12m-5-5 5 5-5 5',
  eye:'M2 12q10-15 20 0-10 15-20 0 M15 12a3 3 0 1 0-6 0 3 3 0 0 0 6 0',
  download:'M12 3v12m-5-5 5 5 5-5 M4 15v5h16v-5',alert:'M12 3l10 17H2z M12 9v4m0 3h.1'
};
const ico=k=>`<svg viewBox="0 0 24 24" aria-hidden="true" fill="none" stroke="currentColor" stroke-linecap="round" stroke-linejoin="round" stroke-width="${k==='more'?3.8:1.8}"><path d="${glyphs[k]}"/></svg>`;
const appIcon=w=>`<span class="appIcon" style="--ico:${clients[w.kind][3]}">${ico(clients[w.kind][2])}</span>`;
function btn(cmd,icon,label,cls='',tip='',disabled=''){
  const desc=disabled||tip;
  return `<button type="button" data-cmd="${cmd}" class="${cls}" ${desc?`title="${esc(desc)}"`:''} ${!label?`aria-label="${esc(tip)}"`:''} ${disabled?'disabled':''}>${icon?ico(icon):''}${label}</button>`;
}
const iconBtn=(cmd,k,tip,cls='',disabled='')=>btn(cmd,k,'','icon '+cls,tip,disabled);
const menuBtn=(cmd,k,label,hint='',disabled='')=>btn(cmd,k,label+(hint?`<small>${esc(hint)}</small>`:''),'','',disabled);
const titleOf=w=>`${w.title} · ${w.app}`;
const iconTitle=id=>[tr('North','Norte'),tr('Photos','Fotos'),'Brief.txt'][id];
const current=()=>win(state.selected);
const screen=i=>tr('Display ','Pantalla ')+i;
const selectedCmd=()=>current()?'activate:'+state.selected:'search';
const panelState={type:'',id:'',origin:'',filter:'',sub:'',msg:'',error:false};
let peekId='',hoverId='',drag=null,cornerTimer,settingRecord='',activeIcon='',enterArm='',feedbackTimer,settingsScroll=0;
function focusCmd(cmd){
  const el=cmd==='search'?$('search'):document.querySelector(`#shell [data-cmd="${cmd}"]:not(:disabled)`);
  if(el){el.focus({preventScroll:true});el.scrollIntoView({block:'nearest',inline:'nearest'});return true}
  return false;
}
function focusBack(cmd){if(!focusCmd(cmd)&&!focusCmd(selectedCmd())&&!focusCmd('overview'))work.focus({preventScroll:true})}
function select(id,focus=false){
  if(!win(id)||!matches(win(id)))return;
  state.selected=id;
  for(const el of work.querySelectorAll('[data-win]')){
    const on=el.dataset.win===id;el.classList.toggle('selected',on);
    const b=el.querySelector('.target');b?.setAttribute('aria-pressed',String(on));
  }
  updateDock();
  if(focus)focusBack('activate:'+id);
}
function drawBar(){
  const s=state, over=s.mode==='overview';
  const home=btn('overview','windows',tr('Open overview','Abrir vista general'),'primary');
  const middle=over&&!s.showingFile?`<label class="search">${ico('search')}<input id="search" type="search" autocomplete="off" spellcheck="false" maxlength="120" aria-label="${tr('Search windows','Buscar ventanas')}" placeholder="${tr('Search windows or apps','Buscar ventanas o aplicaciones')}" value="${esc(s.query)}"><span id="queryInfo"></span></label>`:
    `<div class="centerBar row">${s.showingFile?btn('escape','x',tr('Cancel file drag','Cancelar arrastre'),'filled'):home}</div>`;
  const tool=(cmd,k,label,cls='')=>btn(cmd,k,`<span>${label}</span>`,cls,label).replace('<button ',`<button aria-label="${label}" `);
  const settingsLabel=s.minimizedSettings?tr('Restore settings','Restaurar ajustes'):tr('Settings','Ajustes');
  const start=tr('./','es/');
  bar.innerHTML=`<h1><a class="identity" href="${start}" aria-label="${tr('Back to Amon View','Volver a Amon View')}">${ico('back')}<img src="assets/amon.png" alt="">Amon View <span class="badge">${tr('Web demo','Demo web')}</span></a></h1>${middle}
    <nav class="tools" aria-label="${tr('Demo controls','Controles de la demo')}">
    ${s.showingFile?'':tool('settings','settings',settingsLabel,s.minimizedSettings?'on':'')}
    ${iconBtn('more','more',tr('Demo menu','Menú de la demo'))}
    <a class="download" href="${start}#download" aria-label="${tr('Download for Windows','Descargar para Windows')}">${ico('download')}<span>${tr('Download','Descargar')}</span></a></nav>`;
  if($('search')){
    $('search').oninput=e=>{state.query=e.target.value;state.result=null;reconcile();drawWorkspace();work.scrollTop=0;drawDock();feedback()};
    queryInfo();
  }
}
function queryInfo(){
  if(!$('queryInfo'))return;
  $('queryInfo').innerHTML=state.query?`<span class="row"><small>${visible().length}</small>${iconBtn('clear','x',tr('Clear search','Borrar búsqueda'))}</span>`:'<kbd>/</kbd>';
}
function rail(){
  const s=state;
  const cards=s.desks.map((d,i)=>{
    const now=d.id===s.desk, neighbor=Math.abs(indexOfDesk(s.desk)-i)===1;
    const count=total(d.id), pic=deskEnabled(now?'current':'others');
    const shots=pic?s.windows.filter(w=>w.desk===d.id&&!w.mini).slice(0,6).map((w,j)=>`<img class="miniWin" style="left:${6+j%2*43+j%3*2}%;top:${8+Math.floor(j/2)*17}%" src="${art(w.kind)}" alt="">`).join(''):'';
    const label=d.name+`, ${count} `+tr('windows','ventanas')+(now?tr(', current',', actual'):neighbor?'':tr(', switch one desktop at a time',', cambia de uno en uno'));
    return `<div class="desk ${now?'current':''}" data-desk="${d.id}">
      <button class="deskPic" data-cmd="desk:${d.id}" style="--land:url('${art('view'+(deskEnabled('wallpaper')?d.wall:3))}')" ${now?'aria-current="true"':''} aria-label="${esc(label)}" title="${esc(label)}">${shots}${neighbor?`<span class="neighbor">${ico(i<indexOfDesk(s.desk)?'left':'right')}</span>`:''}</button>
      ${s.desks.length>1?iconBtn('removeDesk:'+d.id,'x',tr('Close desktop ','Cerrar escritorio ')+d.name,'deskTool remove'):''}
      <button class="deskName" data-cmd="rename:${d.id}" aria-label="${esc(tr('Rename ','Renombrar ')+d.name)}" title="${esc(tr('Rename ','Renombrar ')+d.name)}">${esc(d.name)}</button>
      ${iconBtn('deskMenu:'+d.id,'more',tr('Options for ','Opciones de ')+d.name,'deskTool')}
      </div>`;
  }).join('');
  return `<nav class="rail" aria-label="${tr('Virtual desktops','Escritorios virtuales')}">${iconBtn('create:left','add',tr('Create desktop on the left','Crear escritorio a la izquierda'),'addDesk')}<div class="railList">${cards}</div>${iconBtn('create:right','add',tr('Create desktop','Crear escritorio'),'addDesk')}</nav>`;
}
function tile(w,mini=false){
  const on=state.selected===w.id,label=titleOf(w);
  const content=`${appIcon(w)}<span class="crop">${esc(w.title)}</span>`;
  const shot=`<img src="${art(w.kind)}" alt="" draggable="false">`;
  return `<div class="${mini?'mini':'tile'} ${on?'selected':''}" data-win="${w.id}">
    <button class="target" data-cmd="activate:${w.id}" aria-pressed="${on}" title="${esc(label)}" aria-label="${esc((mini?tr('Restore ','Restaurar '):'')+label)}">
    ${mini?content:`<div class="shot">${shot}</div><div class="caption">${content}</div>`}</button>
    ${state.showingFile?'':iconBtn(`menu:${w.id}`,'more',tr('Actions for ','Acciones de ')+w.title,mini?'':'float more')+
    (mini?'':iconBtn(`close:${w.id}`,'x',tr('Close ','Cerrar ')+w.title,'float close'))}</div>`;
}
function icons(){
  if(!deskEnabled('icons'))return '';
  return `<div class="iconRail" role="group" aria-label="${tr('Desktop icons','Iconos del escritorio')}">${[0,1,2,3,4].map(i=>{
    const id=state.slots.indexOf(i);
    if(id===-1)return `<div aria-hidden="true" class="freeSlot" data-slot="${i}"></div>`;
    return btn('icon:'+id,id===2?'note':'folder',iconTitle(id),'fileIcon '+(activeIcon===String(id)?'picked':''),tr('Double-click to open. Right-click for options.','Doble clic para abrir. Clic derecho para opciones.')).replace('<button ',`<button data-slot="${i}" `);
  }).join('')}</div>`;
}
function empty(i,noMatches){
  const msg=noMatches?tr('No matching windows','Sin coincidencias'):tr('No open windows','No hay ventanas abiertas');
  return `<div class="empty"><strong>${msg}</strong>${noMatches?btn('clear','x',tr('Clear search','Borrar búsqueda'),'filled'):state.showingFile?tr('Choose a window on another display.','Elige otra pantalla.'):btn('addWindow:'+i,'add',tr('Add demo window','Añadir ventana de ejemplo'),'filled')}</div>`;
}
function drawWorkspace(){
  const s=state;
  if(s.mode==='desktop'){
    work.innerHTML=`<div class="deskArea">${icons()}<div class="taskbar">${s.windows.filter(w=>w.desk===s.desk).map(w=>btn('task:'+w.id,'',appIcon(w),'',titleOf(w)).replace('<button ',`<button aria-label="${esc(titleOf(w))}" `)).join('')}${iconBtn('addWindow:'+s.display,'add',tr('Open a window','Abrir ventana'))}</div></div>`;return;
  }
  if(s.mode==='window'&&win(s.active)){
    const w=win(s.active);
    work.innerHTML=`<div class="scene"><div class="focusedApp ${s.showingFile?'fileDrop':''}"><div class="line">${appIcon(w)}<strong class="grow crop">${esc(w.title)} · ${w.app}</strong><small>${screen(w.display)}</small>
      ${!s.showingFile?iconBtn('minimize:'+w.id,'min',tr('Minimize','Minimizar'))+iconBtn('close:'+w.id,'x',tr('Close','Cerrar')):''}</div>
      <img alt="${esc(w.title)}" src="${art(w.kind)}"></div>
      ${s.showingFile?btn('drop','download',tr('Drop Brief.txt here','Soltar Brief.txt aquí'),'primary'):btn('expose:'+w.id,'app',tr('Show only ','Mostrar solo ')+w.app,'filled')}</div>`;return;
  }
  const list=visible(),monitors=s.prefs.displays==='current'?[s.display]:[1,2],minis=list.filter(w=>w.mini);
  const showIcons=deskEnabled('icons')&&!s.group&&!s.showingFile;
  const railLeft=work.querySelector('.railList')?.scrollLeft;
  const displays=monitors.map(i=>{
    const wins=list.filter(w=>w.display===i&&!w.mini);
    const title=screen(i);
    return `<section data-display="${i}" class="display" aria-label="${title}">
      <div class="displayTitle"><h2>${ico('screen')}${title} <span class="count">${wins.length}</span></h2>
      ${!s.showingFile?iconBtn('display:'+i,'more',title+tr(' options',' · opciones')):''}</div>
      ${wins.length?`<div class="wall ${wins.length===2?'two':wins.length>3?'many':''}">${wins.map(w=>tile(w)).join('')}</div>`:empty(i,!!s.query)}</section>`;
  }).join('');
  let top=railOn()?rail():'';
  if(s.group)top=`<div class="subbar">${btn('overview','back',tr('All windows','Todas las ventanas'),'filled')}<strong>${esc(s.windows.find(w=>w.appKey===s.group)?.app ?? s.group)} · App Exposé</strong></div>`;
  if(s.showingFile)top=`<div class="subbar"><strong>${tr('Brief.txt · Choose a window, then drop in the app','Brief.txt · Elige la ventana y suelta en la aplicación')}</strong></div>`;
  work.innerHTML=`<div class="overview ${showIcons?'withIcons':''}">${top}
    ${showIcons?icons():''}<div class="displays ${monitors.length===1?'one':''}">${displays}</div>
    ${minis.length?`<div class="shelf"><span>${ico('min')}${tr('Minimized','Minimizadas')}</span>${minis.map(w=>tile(w,true)).join('')}</div>`:''}</div>`;
  const strip=work.querySelector('.railList');
  if(strip){
    if(railLeft!==undefined)strip.scrollLeft=railLeft;
    const card=strip.querySelector('.current');
    if(card){const b=card.getBoundingClientRect(),r=strip.getBoundingClientRect();if(b.left<r.left||b.right>r.right)strip.scrollLeft+=(b.left+b.right-r.left-r.right)/2}
  }
  queryInfo();
}
function drawDock(){
  const s=state,over=s.mode==='overview',w=current();
  const hint=(key,t)=>`<span><kbd>${key}</kbd>${t}</span>`;
  const compact=t=>`<span class="secondaryText">${t}</span>`;
  dock.innerHTML=
    `<div class="cluster">${iconBtn('toggleDesktop','screen',tr('Show or restore desktop','Mostrar o restaurar escritorio'),'filled')}
    ${over&&!s.showingFile?btn(s.group?'overview':'expose:'+s.selected,'app',compact(s.group?tr('All windows','Todas'): 'App Exposé'),'filled',s.group?tr('All windows','Todas'):'App Exposé',!s.group&&!w?tr('Select a window','Elige una ventana'):'').replace('<button ',`<button aria-label="${s.group?tr('All windows','Todas'):'App Exposé'}" `):''}
    ${iconBtn('help','key',tr('Keyboard shortcuts','Atajos de teclado'))}</div>
    <div class="hints">${over?hint('↑ ↓ ← →',tr('Navigate','Navegar'))+hint(tr('Space','Espacio'),tr('Preview','Ampliar'))+hint('Esc',tr('Back','Volver')):hint('Esc',tr('Overview','Resumen'))}</div>
    <div class="cluster">${s.showingFile?btn('escape','x',tr('Cancel','Cancelar'),'filled'):over?iconBtn('preview','expand',tr('Enlarge preview','Ampliar vista'),'filled')+btn('move','move',tr('Move','Mover'),'filled')+btn('open','',tr('Open','Abrir')+' <kbd>↵</kbd>','primary'):btn('overview','windows',tr('Overview','Resumen'),'primary')}</div>`;
  updateDock();
}
function updateDock(){
  const w=current();
  const groupButton=dock.querySelector('[data-cmd^="expose:"]');
  if(groupButton){groupButton.dataset.cmd='expose:'+state.selected;groupButton.disabled=!w}
  for(const name of ['move','preview','open']){
    const b=dock.querySelector(`[data-cmd="${name}"]`);if(!b)continue;
    const why=!w?tr('Select a window first.','Selecciona una ventana.'):name!=='open'&&w.mini?tr('Restore it first.','Restáurala primero.'):'';
    b.disabled=!!why;
    if(why)b.title=why;else b.title=name==='preview'?tr('Enlarge preview','Ampliar vista'):'';
  }
}
function feedback(){
  const s=state;
  statusLine.className=s.result?.error?'error':'';
  if(panel.open){statusLine.innerHTML='';return}
  statusLine.innerHTML=s.result?`${esc(s.result.msg)} ${iconBtn('dismiss','x',tr('Dismiss','Ocultar'))}`:'';
}
function notify(msg,error=false){state.result={msg,error};if(panel.open)panelFeedback(msg,error);else feedback()}
function theme(){
  const s=state,el=document.documentElement;
  el.lang=s.lang;
  document.title=tr('Amon View · Interactive Windows 11 demo','Amon View · Demo interactiva para Windows 11');
  el.style.setProperty('--wall',`url("${art('view'+space(s.desk).wall)}")`);
  el.style.setProperty('--shade',s.mode==='desktop'?.05:Math.round(s.prefs.dim*.67)/100);
  el.style.setProperty('--selection',({White:'#ffffff',Mint:'#89edb0',Blue:'#70baff'})[s.prefs.border]);
  document.body.classList.toggle('reduce',s.prefs.reduce);
  document.body.dataset.size=s.prefs.size;
}
function render(focus){
  hoverId='';reconcile();theme();drawBar();drawWorkspace();drawDock();feedback();
  if(focus&&!panel.open)focusBack(focus);
  if(focus==='search')work.scrollTop=0;
}
