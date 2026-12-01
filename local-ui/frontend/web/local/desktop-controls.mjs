export function element(tag, cls, text) {
  const node=document.createElement(tag);
  if(cls)node.className=cls;
  if(text!=null)node.textContent=text;
  return node;
}
export function button(label,run,_icon=null,cls='btn secondary'){
  const node=element('button',cls,label);
  node.type='button';node.onclick=run;
  return node;
}
