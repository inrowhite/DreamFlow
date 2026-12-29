// 执行隔离冒烟的真实脚本和聊天页刷新函数。每个测试用独立的窗口和可手动放行的请求。
import {test} from 'node:test'
import assert from 'node:assert/strict'
import {readFileSync} from 'node:fs'
import vm from 'node:vm'
import {setImmediate as tick} from 'node:timers/promises'
import ts from 'typescript'
import {historyChanged} from '../chat.ts'

const source=path=>readFileSync(new URL('../../'+path,import.meta.url),'utf8').replaceAll('\r','')
function between(text,start,end){
  const i=text.indexOf(start),j=text.indexOf(end,i)
  assert.ok(i>=0 && j>i,start)
  return text.slice(i,j)
}
const script=source('Desktop/RegenerationProbe.js')
const cleanup='window.regenProbe?.dispose()'
const page=source('Web/ChatPage.vue')
const api=between(source('Web/service.ts'),'async function api(','changes.onreconnecting')
const refresh=between(page,'async function refresh()','async function pageBy(')
const condition=page.match(/<button v-if="([^"]+)" class="compare" data-compare/)[1]
const code=ts.transpileModule(api+'\n'+refresh,{compilerOptions:{target:ts.ScriptTarget.ES2022}}).outputText
const room={id:'12345678-1234-1234-1234-123456789012',history:0,last:4}
const path='/api/chat/'+room.id
const progress={state:'candidate',text:'完整候选',target:'line'}
const view={room,items:[{id:'line',sequence:2,version:1}],progress,input:{conversationId:room.id}}
const ref=value=>({value})

function site(){
  const calls=[],errors=[],listeners=new EventTarget()
  function original(url,options){
    if(url==='/api/chat/list')return Promise.resolve(Response.json({items:[room]}))
    assert.equal(url,path)
    const wire=Promise.withResolvers(),clone=Promise.withResolvers(),body=Promise.withResolvers()
    const response=Response.json(view)
    const copy=response.clone.bind(response)
    // 在克隆时取得独立可读流。业务代码允许先于观察器消费原响应。
    response.clone=()=>{
      const other=copy()
      return {json:()=>{clone.resolve();return body.promise.then(()=>other.json())}}
    }
    const call={wire,clone,body,response,options,send:()=>wire.resolve(response),finish:()=>body.resolve()}
    calls.push(call)
    return wire.promise
  }
  const state={sendFetch:original,fetch:original,AbortController,
    addEventListener:listeners.addEventListener.bind(listeners),removeEventListener:listeners.removeEventListener.bind(listeners),
    alive:true,connected:ref(true),working:ref(false),ticket:1,loading:undefined,again:false,
    rooms:ref([room]),ready:ref(true),room:ref(room),progress:ref(progress),pinned:ref(false),
    newer:ref(false),lines:ref([]),combine:()=>[],historyChanged,usage:ref(null),online:ref(false),composing:false,
    draft:ref(null),retry:ref(null),issue:ref(''),observe:e=>errors.push(e)}
  state.window=state
  const context=vm.createContext(state)
  const run=js=>vm.runInContext(js,context)
  run(code+'\nconst real=api;api=async(...args)=>{try{return await real(...args)}catch(e){observe(e);throw e}}')
  const start=()=>{run(script);assert.notEqual(state.fetch,original);return state.regenProbe}
  const close=()=>{run(cleanup);assert.equal(state.fetch,original);assert.equal(state.regenProbe,undefined)}
  const current=()=>run('refresh()')
  function verify(){
    const compare=run('((progress)=>'+condition+')(progress.value)')
    console.log(JSON.stringify({restored:state.fetch===original,errors:errors.map(e=>e.name),
      progress:state.progress.value?.state??null,compare,issue:state.issue.value}))
    assert.deepEqual(errors,[])
    assert.equal(state.issue.value,'')
    assert.equal(state.progress.value?.state,'candidate')
    assert.equal(state.progress.value.text,progress.text)
    assert.equal(compare,true)
    assert.equal(state.fetch,original)
  }
  return {calls,state,errors,listeners,original,start,close,current,verify,run}
}

for(const mode of ['plain','normal','fetch','clone','exception','next round']){
  test('candidate survives '+mode,async()=>{
    const s=site()
    if(mode!=='plain')s.start()
    const task=s.current()
    await tick()
    const [req]=s.calls
    if(mode==='clone'){req.send();await req.clone.promise}
    if(mode==='exception'){
      assert.throws(()=>{try{throw Error('exit')}finally{s.close()}},/exit/)
    }else if(mode!=='plain' && mode!=='normal')s.close()
    const next=mode==='next round'?s.start():null
    req.send();req.finish()
    await task;await tick()
    if(next){
      console.log('stale changed next candidate='+next.candidate)
      assert.equal(next.candidate,false)
      s.close()
    }
    if(mode==='normal')s.close()
    s.verify()
    assert.equal(s.calls.length,1)
    assert.ok(req.response.bodyUsed)
  })
}

test('several responses out of order across cleanup',async()=>{
  const s=site()
  s.start()
  const task=s.current()
  await tick()
  const options={method:'GET'}
  const other=s.state.fetch(path,options)
  const [first,last]=s.calls
  assert.equal(last.options,options)
  last.send();await last.clone.promise
  s.close()
  first.send();first.finish();last.finish()
  const results=await Promise.allSettled([task,other])
  await tick()
  s.verify()
  assert.equal(results[1].value,last.response)
  assert.deepEqual(await results[1].value.json(),view)
  assert.equal(s.calls.length,2)
})

for(const kind of ['network','http','abort']){
  test('preserve real '+kind+' failure',async()=>{
    const s=site()
    s.start()
    const task=s.current()
    await tick()
    const error=kind==='abort'?new DOMException('cancel','AbortError'):new TypeError('network')
    if(kind==='http')s.calls[0].wire.resolve(Response.json({error:'offline'},{status:503}))
    else s.calls[0].wire.reject(error)
    await task
    s.close()
    assert.equal(s.errors.length,1)
    if(kind==='http')assert.equal(s.errors[0].status,503)
    else assert.equal(s.errors[0],error)
    assert.equal(s.state.progress.value,null)
    assert.ok(s.state.issue.value)
    console.log('expected',kind,s.errors[0].name,s.state.issue.value)
  })
}

test('observer failure is visible without consuming or rejecting the page',async()=>{
  const s=site(),probe=s.start()
  const task=s.current()
  await tick()
  const [req]=s.calls
  req.send();await req.clone.promise
  req.body.reject(new SyntaxError('observation'))
  await task;await tick()
  assert.deepEqual([...probe.errors],['observer:SyntaxError'])
  s.close()
  s.verify()
})

test('cleanup is repeatable and preserves another fetch owner and the next probe',async()=>{
  const s=site()
  const prior=(...args)=>s.original(...args)
  s.state.fetch=prior
  const first=s.start()
  first.dispose()
  assert.equal(s.state.fetch,prior)
  const next=s.start()
  first.dispose()
  assert.equal(s.state.regenProbe,next)
  const other=()=>{}
  s.state.fetch=other
  next.dispose();next.dispose()
  assert.equal(s.state.fetch,other)
  for(const type of ['error','unhandledrejection'])s.listeners.dispatchEvent(new Event(type))
  assert.equal(first.errors.length+next.errors.length,0)
})

test('script errors and rejected promises remain observable until disposal',()=>{
  const s=site(),probe=s.start()
  for(const type of ['error','unhandledrejection'])s.listeners.dispatchEvent(new Event(type))
  assert.deepEqual([...probe.errors],['script:Error','promise:Error'])
  s.close()
})

for(const mode of ['completed','failed','disposed']){
  test('additional GET '+mode+' settles without escaping rejection',async()=>{
    const s=site(),probe=s.start()
    const waiting={items:[{},{},{},{}],progress:{state:'waiting',text:'（轻轻'}}
    const first=s.state.fetch(path)
    s.calls[0].wire.resolve(Response.json(waiting))
    await first;await tick()
    assert.ok(probe.read)
    probe.query()
    const extra=s.calls[1]
    if(mode==='disposed'){
      extra.options.signal.addEventListener('abort',()=>extra.wire.reject(extra.options.signal.reason))
      s.close()
      assert.ok(extra.options.signal.aborted)
    }else if(mode==='failed')extra.wire.reject(new TypeError('offline'))
    else extra.wire.resolve(Response.json(waiting))
    await probe.done
    assert.equal(s.calls.length,2)
    assert.equal(probe.refreshed,mode==='completed')
    assert.deepEqual([...probe.errors],mode==='failed'?['extra:TypeError']:[])
    if(mode!=='disposed')s.close()
  })
}

for(const pending of ['request','body']){
  test('handoff to comparison while page awaits '+pending,async()=>{
    const s=site(),probe=s.start()
    const task=s.current()
    await tick()
    const req=s.calls[0]
    if(pending==='body'){req.send();await req.clone.promise}
    probe.stopPages()
    assert.equal(s.state.fetch,s.original)
    assert.equal(s.state.regenProbe,probe)
    req.send();req.finish()
    await task;await tick()
    assert.equal(probe.candidate,false)
    assert.equal(probe.errors.length,0)
    s.verify()
    s.close()
  })
}
