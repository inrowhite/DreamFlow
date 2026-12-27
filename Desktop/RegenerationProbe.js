// 仅由隔离桌面冒烟加载。每次安装单独持有状态，迟到的响应不能接触下一次安装。
(()=>{
  if(window.regenProbe)throw Error('probe already active')
  const errors=[]
  const probe={read:false,candidate:false,refreshed:false,errors}
  const extra=new AbortController()
  let disposed=false,path,target,clicks=0,started=0,returned=0,matched=false,version=false
  let pageMatches=false,extraState='idle',requests=0,responses=0
  const fail=(where,e)=>errors.push(where+':'+(e?.name||'Error'))
  const onError=e=>fail('script',e.error)
  const onReject=e=>fail('promise',e.reason)
  const clicked=e=>{if(e.target.closest?.('[data-compare]'))clicks++}

  function observe(matches,consume){
    const previous=window.fetch
    let active=true
    function wrapped(...args){
      const request=Reflect.apply(previous,this,args)
      const url=args[0]
      if(active && typeof url==='string' && matches(url)){
        // 先注册独立的只读观察分支，原 Promise 和响应直接交给业务代码。
        request.then(async response=>{
          if(!active || !response.ok)return
          const value=await response.clone().json()
          if(active)consume(url,value)
        },()=>{}).catch(e=>fail('observer',e))
      }
      return request
    }
    window.fetch=wrapped
    return ()=>{
      active=false
      if(window.fetch===wrapped)window.fetch=previous
    }
  }

  const stopPages=observe(url=>{
    if(!url.startsWith('/api/chat/') || url.length!==46)return false
    requests++
    return true
  },(url,page)=>{
    responses++
    if(page.progress?.state==='waiting' && page.progress.text==='（轻轻'){
      path=url
      probe.read=true
    }
    if(page.progress?.state==='candidate'){
      probe.candidate=true
      target=page.progress.target
      pageMatches=url===path && page.room.history===0 && page.room.last===4 &&
        page.items.some(item=>item.id===target && item.sequence===2 && item.version===1)
    }
  })
  probe.stopPages=stopPages
  probe.query=()=>{
    if(!path || extraState!=='idle')throw Error('invalid additional read')
    extraState='pending'
    probe.done=(async()=>{
      try{
        const response=await window.fetch(path,{signal:extra.signal})
        if(!response.ok)throw Error('extra response')
        const page=await response.json()
        probe.refreshed=page.items.length===4 && page.progress?.state==='waiting'
        extraState=probe.refreshed?'complete':'unexpected'
        if(!probe.refreshed)fail('extra',null)
      }catch(e){
        extraState=extra.signal.aborted?'cancelled':'failed'
        if(!extra.signal.aborted)fail('extra',e)
      }
    })()
  }

  let stopVersions
  probe.stopVersions=()=>stopVersions?.()
  probe.compare=()=>{
    if(stopVersions || !probe.candidate || !pageMatches)throw Error('invalid comparison')
    const button=document.querySelector('[data-compare]')
    probe.before={present:!!button,enabled:button?.matches(':enabled')===true,
      connected:document.querySelector('.shell')?.dataset.connection==='connected',candidate:probe.candidate}
    if(!Object.values(probe.before).every(Boolean))throw Error('missing comparison')
    stopVersions=observe(url=>{
      if(!url.startsWith(path+'/messages/'))return false
      started++
      matched=url===path+'/messages/'+target
      return true
    },(_,record)=>{
      returned++
      version=record.editions.length===1 && record.editions[0].current && record.editions[0].version===1
    })
    button.click()
    if(clicks!==1)throw Error('comparison click')
  }
  probe.snapshot=()=>{
    const dialog=document.querySelector('dialog[aria-label="消息与版本"]')
    const button=dialog?.querySelector('[data-adopt]')
    const rect=button?.getBoundingClientRect()
    const busy=!!dialog?.querySelector('[role=status]')
    return {before:probe.before,requests,responses,extra:extraState,clicks,started,returned,matched,version,pageMatches,
      busy,locked:button && !busy?button.disabled:null,alert:!!dialog?.querySelector('[role=alert]'),
      box:rect?[rect.left,rect.top,rect.right,rect.bottom]:null,viewport:[innerWidth,innerHeight],
      scale:devicePixelRatio,focus:document.hasFocus(),errors}
  }
  probe.dispose=()=>{
    if(disposed)return
    disposed=true
    stopPages()
    stopVersions?.()
    window.removeEventListener('click',clicked,true)
    window.removeEventListener('error',onError)
    window.removeEventListener('unhandledrejection',onReject)
    if(window.regenProbe===probe)delete window.regenProbe
    if(extraState==='pending')extra.abort()
  }
  window.regenProbe=probe
  window.addEventListener('error',onError)
  window.addEventListener('unhandledrejection',onReject)
  window.addEventListener('click',clicked,true)
  return true
})()
