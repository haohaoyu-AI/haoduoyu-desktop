// Exercise the shipped renderer against a synthetic recognizer. No audio devices or network.
export async function exerciseDeferredSpeech({page,origin},mode) {
  await page.goto(origin+'/?page=todos');
  const field=page.locator('#todo-text'),mic=page.locator('[data-voice-target=todo]');
  await mic.waitFor();
  await page.evaluate(mode=>{
    const bridge=chrome.webview;
    const probe=window.speechLifecycle={tracksStopped:0};
    const post=bridge.postMessage.bind(bridge);
    bridge.postMessage=message=>{
      if(Array.isArray(message)){
        if(message[0]==='haoduoyu:speech-start'){probe.id=message[1];return;}
        if(message[0]==='haoduoyu:voice-send'){probe.upload=message[1];return;}
      }
      return post(message);
    };
    localStorage.setItem('haoduoyu.desktop.speechMode',mode);
    navigator.mediaDevices.getUserMedia=async()=>({getTracks:()=>[{stop(){probe.tracksStopped++;}}]});
    window.MediaRecorder=class {
      static isTypeSupported(){return true;}
      state='inactive'; mimeType='audio/webm';
      start(){this.state='recording';}
      stop(){
        this.state='inactive';
        this.ondataavailable({data:new Blob(['synthetic fixture'],{type:this.mimeType})});
        queueMicrotask(()=>this.onstop());
      }
    };
    probe.emit=data=>bridge.dispatchEvent(new MessageEvent('message',{data}));
    probe.speech=(event,text)=>probe.emit({type:'haoduoyu:speech',id:probe.id,event,text,reason:'silence'});
  },mode);
  await mic.click();
  let visibleText='';
  if(mode==='local'){
    await page.waitForFunction(()=>Boolean(speechLifecycle.id));
    await page.evaluate(()=>{speechLifecycle.speech('ready');speechLifecycle.speech('hypothesis','已显示');});
    await page.waitForFunction(()=>document.querySelector('#todo-text').value==='已显示');
    visibleText='已显示';
  }else{
    await mic.click();
    await page.waitForFunction(()=>Boolean(speechLifecycle.upload));
  }
  await field.evaluate(el=>el.dispatchEvent(new CompositionEvent('compositionstart',{bubbles:true})));
  await page.evaluate(mode=>{
    if(mode==='local'){
      speechLifecycle.speech('result','延后结果');
      speechLifecycle.speech('end');
    }else{
      speechLifecycle.emit({type:'haoduoyu:voice-result',id:speechLifecycle.upload,status:200,text:'延后结果'});
    }
  },mode);
  // The recorder has stopped and its async reply finished. Its edit is still waiting for the IME.
  await page.waitForFunction(()=>speechLifecycle.tracksStopped>0 &&
    !document.querySelector('[data-voice-target=todo]').matches('.is-recording,.is-transcribing'));
  const beforeHide=await field.inputValue();
  await page.evaluate(()=>speechLifecycle.emit({type:'haoduoyu:voice-stop'}));
  await field.evaluate(async el=>{
    el.dispatchEvent(new CompositionEvent('compositionend',{bubbles:true}));
    // The editor runs deferred composition callbacks on the next turn.
    await new Promise(resolve=>setTimeout(resolve,30));
  });
  const afterHide=await field.inputValue();
  return {mode,visibleText,beforeHide,afterHide,preserved:visibleText===beforeHide && visibleText===afterHide};
}
