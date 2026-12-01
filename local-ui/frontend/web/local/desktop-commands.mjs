import {element, glyph, button} from './desktop-controls.mjs';

export function commandPalette(commands, shortcut) {
  const dialog = element('dialog', 'desktop-commands');
  dialog.setAttribute('aria-label', '命令面板');
  const bar = element('div','desk-query'), input = element('input');
  input.placeholder = '搜索命令、模块或待办'; input.setAttribute('aria-label','搜索命令');
  bar.append(glyph('search',20),input,button('Esc',()=>dialog.close(),null,'desk-key'));
  const list = element('div','desk-command-list'), footer = element('footer','','↑ ↓  选择　　 Enter  打开');
  dialog.append(bar,list,footer); document.body.append(dialog);
  let previous;
  function render() {
    let group = '';
    const q = input.value.trim().toLocaleLowerCase(); list.replaceChildren();
    for (const [section, name, symbol, keys, run] of commands()) {
      const at = name.toLocaleLowerCase().indexOf(q);
      if (at < 0) continue;
      if (group !== section) {group=section;list.append(element('h3','',group));}
      const item = button(name,()=>{dialog.close();run();},symbol,'desk-command');
      const caption=element('span');
      caption.append(name.slice(0,at));
      if(q) caption.append(element('mark','',name.slice(at,at+q.length)));
      caption.append(name.slice(at+q.length));item.append(caption);
      if(keys) item.append(element('kbd','',keys));
      list.append(item);
    }
    if (!list.childElementCount) list.append(element('p','desk-empty','没有匹配的命令或待办'));
  }
  function open(help=false) {
    if(!dialog.open){previous=document.activeElement;dialog.showModal();}
    input.value='';bar.hidden=help;footer.hidden=help;
    if(help) {
      list.replaceChildren(element('h3','','快捷键'));
      for (const [key,name] of [['Ctrl K','命令面板'],['N','添加待办'],['Ctrl Alt '+shortcut(),'全局快速记录'],
        ['Tab','切换快速记录类型'],['Esc','关闭浮层或返回列表']]) {
        const row=element('div','desk-shortcut',name);row.append(element('kbd','',key));list.append(row);
      }
      const back=button('返回命令',()=>open(),null,'desk-command');list.append(back);back.focus();
    } else {render();input.focus();}
  }
  dialog.onclose=()=>{if(!dialog.open && (document.activeElement===document.body || dialog.contains(document.activeElement)))previous?.focus();};
  input.oninput=render;
  dialog.onkeydown=e=>{
    if(e.isComposing || e.keyCode===229)return;
    const choices=[...list.querySelectorAll('button')], i=choices.indexOf(document.activeElement);
    if(['ArrowUp','ArrowDown'].includes(e.key)&&choices.length){
      e.preventDefault();const next=i<0?(e.key==='ArrowDown'?0:choices.length-1):i+(e.key==='ArrowDown'?1:-1);
      choices[(next+choices.length)%choices.length].focus();
    } else if(e.key==='Enter'&&document.activeElement===input){e.preventDefault();choices[0]?.click();}
  };
  return open;
}
