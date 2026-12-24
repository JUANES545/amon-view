'use strict';
const defaults = () => ({
  shortcut:'Win+W', secondary:'', displays:'all', border:'White', size:'Standard',
  dim:63, shelf:true, appShelf:true, reduce:false, cornerOn:true, corner:'Top left', delay:500,
  strip:true, current:true, others:true, wallpaper:true, icons:true, files:true
});
const clients = {
  journal3:['Browser','Navegador','globe','#5bb5eb'],
  journal1:['Browser','Navegador','globe','#5bb5eb'],
  journal2:['Browser','Navegador','globe','#5bb5eb'],
  code:['Editor','Editor','code','#80a3ff'],
  files:['Explorer','Explorador','folder','#f6c261'],
  posters:['Design','Diseño','pen','#df9dfb'],
  notes:['Notes','Notas','note','#ffd975'],
  music:['Music','Música','music','#ff869a'],
  terminal:['Terminal','Terminal','term','#9ce3bc']
};
const datasets = ['journal3','code','files','posters','notes','music','journal1','terminal','journal2'];
function initialState(lang='en'){
  const s={lang,mode:'overview',desks:[],windows:[],seq:0,desk:'d2',selected:'w4',active:'w4',
    display:1,query:'',group:'',prefs:defaults(),result:null,showingFile:false,slots:[0,1,2],tab:'general'};
  for(const names of [{en:'Travel',es:'Viajes'},{en:'Studio',es:'Estudio'},{en:'Personal',es:'Personal'}])newDesk(s,names);
  for(const [kind,monitor,desk,mini] of [
    ['journal3',1],['code',1],['files',1],['posters',2],['music',2],['notes',2],
    ['journal1',1,'d2',true],['terminal',2,'d2',true],['journal1',1,'d1'],['notes',1,'d1'],
    ['files',2,'d1'],['journal2',1,'d3'],['music',2,'d3'],['notes',2,'d3']])newWindow(s,kind,monitor,desk,mini);
  return s;
}
function newDesk(s,names,left=false){
  const desk={id:`d${++s.seq}`,wall:[1,0,2,3][(s.seq-1)%4],names,
    get name(){return this.alias ?? this.names[s.lang]}};
  s.desks[left?'unshift':'push'](desk);return desk;
}
function newWindow(s,kind,display=1,desk=s.desk,mini=false){
  const [appKey,spanishApp]=clients[kind];
  const w={id:`w${++s.seq}`,kind,appKey,display,desk,mini,
    get title(){return sampleTitle(kind,s.lang)},
    get app(){return s.lang==='es'?spanishApp:appKey}};
  s.windows.push(w);return w;
}
const win=id=>state.windows.find(w=>w.id===id);
const space=id=>state.desks.find(d=>d.id===id);
const indexOfDesk=id=>state.desks.findIndex(d=>d.id===id);
const deskEnabled=k=>state.prefs[k]&&(!['current','others','wallpaper'].includes(k)||state.prefs.strip);
const railOn=()=>deskEnabled('strip')&&!state.group&&!state.showingFile&&state.mode==='overview';
const total=id=>state.windows.filter(w=>w.desk===id).length;
const fold=s=>s.normalize('NFD').replace(/\p{Diacritic}/gu,'').toLowerCase().trim();
function matches(w){
  if(w.desk!==state.desk)return false;
  if(state.prefs.displays==='current'&&state.display!==w.display)return false;
  if(state.group&&w.appKey!==state.group)return false;
  if(w.mini&&(state.showingFile||!(state.group?state.prefs.appShelf:state.prefs.shelf)))return false;
  return fold(`${w.title} ${w.app} ${sampleTitle(w.kind,'en')} ${w.appKey}`).includes(fold(state.query));
}
function visible(){
  return state.windows.filter(matches).sort((a,b)=>Number(a.mini)-Number(b.mini)||a.display-b.display);
}
function reconcile(){
  if(!space(state.desk))state.desk=state.desks[0].id;
  if(!win(state.active)||win(state.active).desk!==state.desk||win(state.active).mini)
    state.active=state.windows.find(w=>w.desk===state.desk&&!w.mini)?.id||'';
  const list=visible();
  if(!list.some(w=>w.id===state.selected))state.selected=list[0]?.id||'';
}
function appShortcut(p=state.prefs){
  if(p.secondary)return p.secondary;
  const parts=p.shortcut.split('+');
  if(parts.includes('Shift'))return '';
  parts.splice(-1,0,'Shift');return parts.join('+');
}
function invalidName(id,value){
  const text=value.trim();
  const units=Intl.Segmenter?new Intl.Segmenter(state.lang).segment(text):text;
  if(!text||[...units].length>40)return tr('Use 1–40 characters.','Usa entre 1 y 40 caracteres.');
  if(state.desks.some(d=>d.id!==id&&fold(d.name)===fold(value)))return tr('That name is already in use.','Ese nombre ya existe.');
  return '';
}
function reason(a){
  const w=win(a.id),d=space(a.dest),idx=indexOfDesk(a.id);
  if(['move','switch','create','reorder','removeDesk','rename','carry'].includes(a.type)&&!railOn())return tr('Desktop strip unavailable.','Franja no disponible.');
  const task=['activate','close','minimize'].includes(a.type)&&state.mode!=='overview'&&w?.desk===state.desk;
  if(['move','carry','activate','send','close','minimize','fileTarget'].includes(a.type)&&(!w||(!task&&!matches(w))))
    return tr('Window no longer available.','La ventana ya no está disponible.');
  if(['move','carry','send'].includes(a.type)&&w.mini)
    return tr('Restore the window first.','Restaura la ventana primero.');
  if(['move','carry','switch'].includes(a.type)&&(!d||d.id===state.desk))return tr('Choose a different desktop.','Elige otro escritorio.');
  if(a.type==='switch'&&Math.abs(indexOfDesk(state.desk)-indexOfDesk(a.dest))!==1)return tr('Choose a neighboring desktop.','Elige un escritorio vecino.');
  if(a.type==='send'&&(state.prefs.displays!=='all'||a.dest===w.display||![1,2].includes(a.dest)))return tr('Two active displays required.','Se necesitan dos pantallas activas.');
  if(['removeDesk','rename','reorder'].includes(a.type)&&idx<0)return tr('Desktop no longer available.','El escritorio ya no está disponible.');
  if(a.type==='removeDesk'&&state.desks.length<2)return tr('Keep one desktop.','Conserva un escritorio.');
  if(a.type==='rename')return invalidName(a.id,a.value);
  if(a.type==='reorder'&&(a.to<0||a.to>=state.desks.length||a.to===idx))return tr('No change in order.','El orden no cambia.');
  if(a.type==='fileTarget'&&(!state.showingFile||w.mini||!deskEnabled('files')))return tr('Choose a visible destination.','Elige un destino visible.');
  if(a.type==='icon'&&(!deskEnabled('icons')||state.slots.includes(a.slot)||a.slot<0||a.slot>4))return tr('Choose an empty spot.','Elige un lugar vacío.');
  return '';
}
function overview(group=''){
  state.mode='overview';state.group=group;state.query='';state.showingFile=false;
  state.selected=state.active;reconcile();
}
function confirmAction(a){
  const w=win(a.id),s=state;
  switch(a.type){
    case 'activate':case 'fileTarget':
      w.mini=false;s.active=s.selected=w.id;s.display=w.display;s.mode='window';s.group='';s.query='';
      s.showingFile=a.type==='fileTarget';break;
    case 'move':case 'carry':
      w.desk=s.desk=a.dest;s.selected=s.active=w.id;s.display=w.display;s.query='';break;
    case 'send':w.display=s.display=a.dest;s.selected=w.id;break;
    case 'switch':s.desk=a.dest;s.query='';s.selected='';s.active='';break;
    case 'create':{
      let n=s.desks.length+1;
      while(s.desks.some(d=>[d.name,d.names.en,d.names.es].some(name=>
        ['desktop '+n,'escritorio '+n].includes(fold(name)))))n++;
      s.desk=newDesk(s,{en:`Desktop ${n}`,es:`Escritorio ${n}`},a.left).id;s.query='';break;
    }
    case 'rename':space(a.id).alias=a.value.trim();break;
    case 'reorder':s.desks.splice(a.to,0,...s.desks.splice(indexOfDesk(a.id),1));break;
    case 'removeDesk':{
      const i=indexOfDesk(a.id),to=s.desks[i===0?1:i-1].id;
      for(const item of s.windows)if(item.desk===a.id)item.desk=to;
      s.desks.splice(i,1);if(s.desk===a.id){s.desk=to;s.query=''}break;
    }
    case 'close':s.windows=s.windows.filter(x=>x!==w);if(s.mode==='window')overview();break;
    case 'minimize':w.mini=true;if(s.mode==='window')overview();break;
    case 'prefs':
      s.prefs={...s.prefs,...a.changes};
      if(a.display)s.display=a.display;
      if(!s.prefs.files)s.showingFile=false;
      break;
    case 'icon':s.slots[Number(a.id)]=a.slot;break;
    case 'drop':s.showingFile=false;break;
  }
  reconcile();
  if(s.mode==='window'&&!s.active)overview();
}
let state=initialState(new URLSearchParams(location.search).get('lang')==='es'?'es':'en');
