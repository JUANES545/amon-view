'use strict';
const cancelButton=()=>btn('cancelPanel','',tr('Cancel','Cancelar'),'filled');
const actions=(cmd,label,cls='primary')=>`<div class="actions">${cancelButton()}${btn(cmd,'',label,cls)}</div>`;
const menu=html=>`<div class="menu">${html}</div>`;
const notice=(s,alert=false)=>`<p class="notice ${alert?'alert':''}">${s}</p>`;
const groupNames=()=>({
  general:[tr('General','General'),'options'],desktop:[tr('Desktop','Escritorio'),'screen'],
  shortcuts:[tr('Shortcuts','Atajos'),'key'],corners:[tr('Hot corners','Esquinas activas'),'corner'],about:[tr('About','Acerca de'),'help']
});
function field(key,label,values,current,disabled=false){
  return `<select aria-label="${esc(label)}" data-field="${key}" ${disabled?'disabled':''}>${values.map(([v,l])=>`<option value="${esc(v)}" ${String(current)===String(v)?'selected':''}>${esc(l)}</option>`).join('')}</select>`;
}
function options(){
  const p=state.prefs;
  return {
    general:[
      ['displays',tr('Overview displays','Pantallas del resumen'),'',[[ 'all',tr('All displays','Todas')],['current',tr('Current display','Pantalla actual')]]],
      ['border',tr('Selection border','Borde de selección'),'',[['White',tr('White','Blanco')],['Blue',tr('Blue','Azul')],['Mint',tr('Mint','Menta')]]],
      ['size',tr('Thumbnail size','Tamaño de miniaturas'),'',[['Compact',tr('Compact','Compacto')],['Standard',tr('Standard','Normal')],['Large',tr('Large','Grande')]]],
      ['dim',tr('Background dimming','Oscurecer el fondo'),'','range'],
      ['shelf',tr('Minimized in Overview','Minimizadas en el resumen')],
      ['appShelf',tr('Minimized in App Exposé','Minimizadas en App Exposé')],
      ['reduce',tr('Reduce animations','Reducir animaciones')],
      ['resetPrefs',tr('Reset settings…','Restablecer ajustes…'),'','action']
    ],
    desktop:[
      ['strip',tr('Virtual desktop strip','Franja de escritorios virtuales')],
      ['current',tr('Current desktop windows','Ventanas del escritorio actual'),'',null,!p.strip],
      ['others',tr('Other desktops’ windows','Ventanas de otros escritorios'),p.strip?tr('Screen sharing can reveal private windows.','Al compartir pantalla podrías mostrar ventanas privadas.'):'',null,!p.strip],
      ['wallpaper',tr('Desktop backgrounds','Fondos de escritorio'),'',null,!p.strip],
      ['icons',tr('Interactive desktop icons','Iconos interactivos'),tr('In Windows, dragging an icon moves it on your desktop.','En Windows, arrastrar un icono cambia su posición real.')],
      ['files',tr('Switch windows while dragging files','Cambiar de ventana al arrastrar archivos')]
    ],
    shortcuts:[
      ['shortcut',tr('Overview','Resumen'),tr('Select the keys to record a shortcut.','Pulsa la combinación para cambiarla.'),'record'],
      ['preset',tr('Presets','Predefinidos'),'','preset'],
      ['secondary','App Exposé',p.secondary?'':tr('Adds Shift by default.','Añade Mayús por defecto.'),'record']
    ],
    corners:[
      ['cornerOn',tr('Open Overview from a corner','Abrir el resumen desde una esquina')],
      ['corner',tr('Corner','Esquina'),'', ['Top left','Top right','Bottom left','Bottom right'].map((v,i)=>[v,tr(v,['Superior izquierda','Superior derecha','Inferior izquierda','Inferior derecha'][i])]),!p.cornerOn],
      ['delay',tr('Delay (ms)','Retardo (ms)'),tr('Press Enter to apply.','Pulsa Intro para aplicar.'),'delay',!p.cornerOn]
    ],
    about:[['version','Amon View',tr('Windows 11 · Free and open source','Windows 11 · Gratis y de código abierto'),'project'],
      ['credits',tr('License and credits','Licencia y créditos'),'MIT · WindowScatter · miguelo96 / RuoChen5251 · JUANES545','credits']]
  };
}
function preference([key,label,help,kind,disabled]){
  const p=state.prefs,off=disabled;
  let ctl='',disabledAttr=off?'disabled':'';
  if(Array.isArray(kind))ctl=field(key,label,kind,p[key],off);
  else if(kind==='action')return btn(key,'reset',label,'danger');
  else if(kind==='range')ctl=`<span class="row wrap"><input aria-label="${label}" type="range" data-field="dim" min="0" max="100" step="1" value="${p.dim}" ${disabledAttr}><output>${p.dim}%</output></span>`;
  else if(kind==='delay')ctl=`<input type="number" data-field="delay" aria-label="${label}" min="0" max="2147483647" value="${p.delay}" ${disabledAttr}>`;
  else if(kind==='record')ctl=btn('record:'+key,'key',settingRecord===key?tr('Press keys…','Pulsa teclas…'):esc(key==='shortcut'?p.shortcut:appShortcut()||tr('Not set','Sin asignar')),'filled','',off?tr('Read-only','Solo lectura'):'');
  else if(kind==='preset')ctl=`<div class="row wrap">${['Win+W','Alt+Tab','Win+Tab'].map(v=>btn('preset:'+v,v===p.shortcut?'check':'',v,v===p.shortcut?'on':'filled','',off?tr('Read-only','Solo lectura'):'').replace('<button ',`<button aria-pressed="${v===p.shortcut}" `)).join('')}</div>`;
  else if(kind==='project')ctl=`<a href="${tr('./','es/')}#download">${tr('Download for Windows','Descargar para Windows')}</a>`;
  else if(kind==='credits')ctl='<a href="https://github.com/JUANES545/amon-view">GitHub</a>';
  else ctl=`<input type="checkbox" switch role="switch" aria-label="${label}" data-field="${key}" ${p[key]?'checked':''} ${disabledAttr}>`;
  const tag=ctl.startsWith('<input')||Array.isArray(kind)||kind==='range'?'label':'div';
  if(help)ctl=ctl.replace(/<(input|select|button) /,`<$1 aria-describedby="hint-${key}" `);
  if(kind==='record')ctl=ctl.replace('<button ',`<button aria-labelledby="name-${key} value-${key}" id="value-${key}" `);
  return `<${tag} class="option" data-option="${key}"><span><span id="name-${key}">${esc(label)}</span>${help?`<small id="hint-${key}">${esc(help)}</small>`:''}</span>${ctl}</${tag}>`;
}
function sample(g){
  const p=state.prefs;
  const frame=active=>`<span class="sampleScreen ${active?'chosen':''}"><i></i><i></i><i></i></span>`;
  let content='';
  if(g==='general')content=frame(true)+(p.displays==='all'?frame(false):'');
  if(g==='desktop'&&p.strip)content=`<span class="sampleStrip">${[false,true,false].map(active=>`<i class="${active?'chosen':''}">${p[active?'current':'others']?ico('windows'):''}</i>`).join('')}</span>`;
  if(g==='corners'&&p.cornerOn)content=`<span class="sampleCorner ${p.corner.replace(' ','')}"><i></i></span>`;
  return content?`<div aria-hidden="true" class="sample ${g}" style="--sample-wall:url('${art(g==='desktop'&&!p.wallpaper?'view3':'view0')}')">${content}</div>`:'';
}
function prefRows(){
  const list=options(),names=groupNames(),query=fold(panelState.filter);
  const keywords={others:'privacy privacidad compartir pantalla',icons:'desktop escritorio',files:'Brief.txt',shortcut:'F13 hotkey',preset:'Win+W Win+Tab Alt+Tab',version:'download descargar github',resetPrefs:'defaults restaurar'};
  const rows=Object.keys(list).map(g=>{
    if(!query&&g!==state.tab)return '';
    const visible=list[g].filter(([k,l,h])=>!query||query.split(/\s+/).every(q=>fold([k,l,h,names[g][0],keywords[k]].join(' ')).includes(q)));
    if(!visible.length)return '';
    let tip='';
    if(g==='shortcuts'&&!query)tip=notice(({
      'Win+W':tr('Replaces Widgets in the native app.','Sustituye Widgets en la app nativa.'),
      'Win+Tab':tr('Replaces Task View in the native app.','Sustituye Vista de tareas en la app nativa.'),
      'Alt+Tab':tr('Replaces the left Alt+Tab switcher in the native app.','Sustituye Alt+Tab izquierdo en la app nativa.')
    }[state.prefs.shortcut]||tr('No system shortcut is registered.','No se registra ningún atajo real.')));
    if(visible.some(row=>row[4]))tip=notice(g==='desktop'?tr('Enable the desktop strip to edit previews and backgrounds.','Activa la franja para cambiar las vistas previas y los fondos.'):tr('Enable hot corners to edit position and delay.','Activa la esquina para cambiar su posición y retardo.'));
    const actions=visible.filter(row=>row[3]==='action');
    return `${query?`<h3>${names[g][0]}</h3>`:sample(g)}${tip}${visible.filter(row=>row[3]!=='action').map(preference).join('')}${actions.length?`<div class="prefActions">${actions.map(preference).join('')}</div>`:''}`;
  }).join('');
  return rows||`<p>${tr('No matching settings.','Ningún ajuste coincide.')}</p>${btn('tab:general','reset',tr('Clear search','Borrar búsqueda'),'filled')}`;
}
function settingsBody(){
  return `<div class="prefs"><nav aria-label="${tr('Settings sections','Secciones de ajustes')}"><label class="search">${ico('search')}<input id="prefSearch" type="search" aria-label="${tr('Find settings','Buscar ajustes')}" placeholder="${tr('Find settings','Buscar ajustes')}" value="${esc(panelState.filter)}"></label>
    ${Object.entries(groupNames()).map(([k,[title,ic]])=>{const active=!fold(panelState.filter)&&state.tab===k;return btn('tab:'+k,ic,title,active?'on':'').replace('<button ',`<button aria-current="${active?'page':'false'}" `)}).join('')}</nav>
    <div class="body" id="prefRows">${prefRows()}</div></div>`;
}
function show(type,id='',origin=''){
  if(!panel.open)panelState.origin=origin||document.activeElement?.dataset?.cmd||(document.activeElement===$('search')?'search':selectedCmd());
  if(type==='settings'&&panelState.type!=='resetPrefs'){
    const saved=state.minimizedSettings;
    panelState.filter=saved?.filter||'';settingsScroll=saved?.scroll||0;
    if(saved){state.tab=saved.tab;state.minimizedSettings=null;drawBar()}
  }
  settingRecord='';enterArm='';panelState.type=type;panelState.id=id;
  paintPanel();
}
function paintPanel(){
  const p=panelState,s=state,w=win(p.id),d=space(p.id),t=p.type;
  let title='',html='',wide=false,zoom=false;
  if(t==='settings'){title=tr('Settings · Web demo','Ajustes · Demo web');wide=true;html=settingsBody()}
  if(t==='more'){
    title=tr('Web demo','Demo web');
    html=notice(tr('Only sample windows appear here. Nothing on your computer changes.','Solo verás ventanas de ejemplo. Nada cambia en tu equipo.'))+
      menu(menuBtn('overview','windows',tr('All windows','Todas las ventanas'))+
        menuBtn('help','key',tr('Keyboard & gestures','Teclado y gestos'))+
        (deskEnabled('files')?menuBtn('file','folder',tr('Try dragging Brief.txt','Probar el arrastre de Brief.txt')):'')+
        menuBtn('lang','globe',tr('Español','English'))+
        menuBtn('reset','reset',tr('Reset demo','Reiniciar demo')));
  }
  if(t==='help'){
    title=tr('Keyboard & gestures','Teclado y gestos');
    html=notice(tr('Windows shortcuts are shown for reference. Use the controls here instead.','Los atajos de Windows son de referencia. Usa aquí los controles en pantalla.'))+
    [[state.prefs.shortcut,tr('Overview','Resumen')],[appShortcut()||'—','App Exposé'],['/ ',tr('Search by title or app','Buscar por título o app')],['← ↑ ↓ → · Tab',tr('Select a window','Seleccionar ventana')],[tr('Enter','Intro'),tr('Open selection','Abrir selección')],[tr('Space','Espacio'),tr('Hold to enlarge, without a search','Mantener para ampliar sin búsqueda')],['Alt + M',tr('Move selected window','Mover selección')],['Shift + F10',tr('Actions for the focused item','Acciones del elemento')],['F6 · F2',tr('Desktop strip · Rename','Franja · Renombrar')],['Alt + S',tr('Show or restore desktop','Mostrar o restaurar escritorio')],['Esc',tr('Cancel or go back','Cancelar o volver')]].map(([k,v])=>`<div class="option"><span>${v}</span><kbd>${esc(k)}</kbd></div>`).join('')+
    `<h3>${tr('Drag alternatives','Alternativas al arrastre')}</h3><p>${tr('Use ••• to move or reorder. While holding a preview, use Ctrl + Left or Right in this demo and release on the original display.','Usa ••• para mover u ordenar. Mantén pulsada una vista, usa Ctrl + izquierda o derecha y suelta sobre la pantalla original.')}</p>`;
  }
  if(t==='menu'&&w){
    title=w.title;
    html=`<p class="line">${appIcon(w)} ${w.app} · ${screen(w.display)} · ${esc(space(w.desk).name)}</p>`+
    menu(menuBtn('activate:'+w.id,'windows',w.mini?tr('Restore','Restaurar'):tr('Open','Abrir'),'Enter')+
      (!w.mini?menuBtn('preview:'+w.id,'expand',tr('Enlarge preview','Ampliar vista'),'Space')+menuBtn('move:'+w.id,'move',tr('Move window','Mover ventana'),'Alt+M'):'')+
      menuBtn('expose:'+w.id,'app','App Exposé · '+w.app,appShortcut())+'<hr>'+
      (!w.mini?menuBtn('minimize:'+w.id,'min',tr('Minimize','Minimizar')):'')+
      btn('close:'+w.id,'x',tr('Close window','Cerrar ventana'),'danger'));
  }
  if(t==='move'&&w){
    title=tr('Move window','Mover ventana');
    const blocked=w.mini;
    const unavailable=blocked?tr('This window cannot be moved.','No se puede mover esta ventana.'):!railOn()?tr('Use Overview with the desktop strip enabled.','Usa el resumen con la franja activada.'):'';
    html=`<p class="line">${appIcon(w)}<strong class="crop">${esc(w.title)}</strong> · ${esc(space(w.desk).name)}</p><h3>${tr('Move to desktop and follow','Mover al escritorio y seguir')}</h3>`+
      (unavailable?notice(unavailable):s.desks.length<2?notice(tr('Create another desktop first.','Crea otro escritorio primero.')):menu(s.desks.filter(d=>d.id!==w.desk).map(d=>menuBtn('to:'+d.id,'windows',esc(d.name),`${total(d.id)} ${tr('windows','ventanas')}`)).join('')))+
      `<h3>${tr('Move to display','Mover a pantalla')}</h3>`+
      (s.prefs.displays!=='all'?notice(tr('Choose All displays in Settings.','Elige Todas las pantallas en Ajustes.')):menu(menuBtn('send:'+(3-w.display),'screen',screen(3-w.display),'',blocked?unavailable:'')));
  }
  if(t==='zoom'&&w){zoom=true;title=titleOf(w);html=`<img class="dialogPreview" alt="${esc(w.title)}" src="${art(w.kind)}"><div class="actions">${cancelButton()}${btn('activate:'+w.id,'',tr('Open','Abrir'),'primary')}</div>`}
  if(t==='deskMenu'&&d){
    title=d.name;const i=indexOfDesk(d.id),last=s.desks.length===1;
    html=`<p>${total(d.id)} ${tr('windows','ventanas')} · ${d.id===s.desk?tr('Current desktop','Escritorio actual'):tr('Virtual desktop','Escritorio virtual')}</p>`+
      menu((Math.abs(i-indexOfDesk(s.desk))===1?menuBtn('desk:'+d.id,'windows',tr('Switch here','Cambiar aquí')):'')+
      menuBtn('rename:'+d.id,'pen',tr('Rename locally','Cambiar nombre local'),'F2')+
      menuBtn('shift:-1','left',tr('Move left','Mover a la izquierda'),'',i===0?tr('First desktop','Primer escritorio'):'')+
      menuBtn('shift:1','right',tr('Move right','Mover a la derecha'),'',i===s.desks.length-1?tr('Last desktop','Último escritorio'):'')+
      btn('removeDesk:'+d.id,'x',tr('Close desktop','Cerrar escritorio'),'danger','',last?tr('Keep one desktop','Conserva un escritorio'):''));
  }
  if(t==='rename'&&d){
    title=tr('Rename desktop','Renombrar escritorio');
    html=`<label class="field">${tr('Local name · 1–40 characters','Nombre local · 1–40 caracteres')}<input id="alias" type="text" value="${esc(d.name)}" autocomplete="off" autofocus></label>`+actions('saveName',tr('Save name','Guardar nombre'));
    if(d.id===s.desk&&s.desks.length>1)html+=`<h3>${tr('Save and switch to','Guardar y cambiar a')}</h3><div class="row wrap">${s.desks.filter(item=>Math.abs(indexOfDesk(d.id)-indexOfDesk(item.id))===1).map(item=>btn('saveName:'+item.id,'windows',esc(item.name),'filled')).join('')}</div>`;
  }
  if(t==='removeDesk'&&d){
    const i=indexOfDesk(d.id),dest=s.desks[i===0?1:i-1];
    title=tr('Close ','Cerrar ')+d.name+'?';
    html=`<p>${total(d.id)} ${tr('windows will move to','ventanas pasarán a')} <strong>${esc(dest?.name)}</strong>. ${tr('The apps stay open.','Las aplicaciones seguirán abiertas.')}</p>`+actions('confirmDesk',tr('Close desktop','Cerrar escritorio'),'danger filled');
  }
  if(t==='display'){
    title=screen(p.id);
    html=menu(menuBtn('addWindow:'+p.id,'add',tr('Add demo window','Añadir ventana'))+
      menuBtn('only:'+p.id,'screen',s.prefs.displays==='all'?tr('Show only this display','Mostrar solo esta pantalla'):tr('Show both displays','Mostrar ambas pantallas')));
  }
  if(t==='icon'){
    title=iconTitle(p.id);
    html=menu(menuBtn('openIcon:'+p.id,'folder',tr('Open item','Abrir elemento'))+[0,1,2,3,4].filter(n=>!s.slots.includes(n)).map(n=>menuBtn('iconMove:'+n,'move',tr('Move to empty spot ','Mover al espacio libre ')+(n+1))).join(''));
  }
  if(t==='resetPrefs'||t==='reset'){
    title=t==='resetPrefs'?tr('Reset demo settings?','¿Restablecer ajustes de la demo?'):tr('Reset the demo?','¿Reiniciar la demo?');
    html=notice(t==='resetPrefs'?tr('Restore Win+W and all six Desktop options for these sample windows.','Recupera Win+W y las seis opciones de escritorio para las ventanas de ejemplo.'):tr('Restore the original windows, displays, desktops and preferences.','Recupera ventanas, pantallas, escritorios y ajustes iniciales.'))+actions('confirm:'+t,t==='resetPrefs'?tr('Reset settings','Restablecer ajustes'):tr('Reset demo','Reiniciar demo'));
  }
  if(!title){closePanel();notify(tr('That item is no longer available.','El elemento ya no existe.'),true);return}
  panel.className=wide?'wide':zoom?'zoom':'';
  panel.setAttribute('aria-label',title);
  panel.innerHTML=`<div class="title"><h2 id="dialogTitle">${esc(title)}</h2>${wide?iconBtn('minSettings','min',tr('Minimize settings','Minimizar ajustes')):''}${iconBtn('cancelPanel','x',tr('Close dialog','Cerrar diálogo'))}</div>${wide?html:`<div class="body">${html}</div>`}<div class="hintLine" role="status" id="panelStatus"></div>`;
  if(!panel.open)panel.showModal();
  if(wide){
    panel.querySelector('.title').insertAdjacentHTML('afterbegin','<img src="assets/amon.png" alt="">');
    $('prefRows').scrollTop=settingsScroll;
    $('prefSearch').oninput=e=>{
      p.filter=e.target.value;settingRecord='';$('prefRows').innerHTML=prefRows();
      $('prefRows').scrollTop=0;
      panel.querySelectorAll('nav button').forEach(b=>{const on=!fold(p.filter)&&b.dataset.cmd==='tab:'+state.tab;b.classList.toggle('on',on);b.setAttribute('aria-current',on?'page':'false')});
    };
  }
  const first=$('alias')||panel.querySelector('.actions [data-cmd=cancelPanel]')||panel.querySelector('.menu button:enabled')||$('prefSearch')||panel.querySelector('button');
  first?.focus({preventScroll:true});if($('alias'))$('alias').select();
}
function panelFeedback(msg,error=false){
  const el=$('panelStatus');if(el){el.classList.toggle('errorText',error);el.textContent=msg}
}
function closePanel(focus=true){
  settingRecord='';enterArm='';
  if(!panel.open)return;
  panel.close();panel.innerHTML='';panelState.type='';
  panel.setAttribute('aria-label','Amon View');
  feedback();if(focus)focusBack(panelState.origin);
}
