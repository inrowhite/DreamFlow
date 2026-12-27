import {test} from 'node:test'
import assert from 'node:assert/strict'
import {readFileSync} from 'node:fs'
import {setImmediate as settle} from 'node:timers/promises'
import {compileScript,parse} from 'vue/compiler-sfc'
import * as vue from 'vue'
import ts from 'typescript'
import * as chat from '../chat.ts'
import * as send from '../chatSend.ts'

// 用项目现有编译器运行真实的 setup、草稿队列和 HTTP 错误处理。
// 手动释放各次读取、发送和通知，不依赖定时器或浏览器执行速度。
function compile(name){
  const source=readFileSync(new URL('../'+name,import.meta.url),'utf8')
  const script=name.endsWith('.vue')?compileScript(parse(source).descriptor,{id:'chat'}).content:source
  const {outputText}=ts.transpileModule(script,{compilerOptions:{module:ts.ModuleKind.CommonJS,target:ts.ScriptTarget.ES2022}})
  const run=new Function('require','exports','window','fetch','ResizeObserver',outputText)
  return (modules,host,fetch)=>{
    const exports={}
    run(key=>modules[key],exports,host,fetch,class{observe(){} unobserve(){}})
    return exports
  }
}
const loadService=compile('service.ts'),loadDrafts=compile('chatDrafts.ts'),loadPage=compile('ChatPage.vue')
const A=crypto.randomUUID(),B=crypto.randomUUID(),turnId=crypto.randomUUID()
const page=(id,texts=[],text='')=>({
  room:{id,history:1,last:texts.length},progress:null,
  items:texts.map((text,i)=>({text,id:id+i,sequence:i+1})),
  input:{conversationId:id,revision:0,alignEnd:true,caret:text.length,text}
})
const response=(data,status=200)=>Response.json(data,{status})
function site(request){
  const calls=[],copies=[],events={}
  const host={chrome:{webview:{postMessage:data=>copies.push(JSON.parse(data.slice(41)))}}}
  const hub={
    state:'Disconnected',starts:0,on:(name,fn)=>events[name]=fn,
    onreconnecting:fn=>events.reconnecting=fn,onreconnected:fn=>events.reconnected=fn,onclose:fn=>events.close=fn,
    async start(){this.starts++;this.state='Connected'}
  }
  class HubConnectionBuilder{
    withUrl(){return this}
    configureLogging(){return this}
    withAutomaticReconnect(){return this}
    build(){return hub}
  }
  const modules={vue:{...vue,onMounted(){},onBeforeUnmount(){}},'./chat':chat,'./chatSend':send,'./ZoomImage.vue':{},'./ChatRequest.vue':{},'./ChatRevisions.vue':{},
    '@microsoft/signalr':{HubConnectionBuilder,HttpTransportType:{},LogLevel:{},
      HubConnectionState:{Disconnected:'Disconnected',Connected:'Connected'}}}
  const service=modules['./service']=loadService(modules,host,async(url,init)=>{
    const path=url.slice(5),cmd=init.body && JSON.parse(init.body)
    calls.push({path,cmd})
    const result=await request(path,cmd)
    if(result instanceof Response)return result
    if(result!==undefined)return response(result)
    if(path==='chat/input')return response({...cmd,revision:cmd.revision+1})
    if(path==='chat/list')return response({items:[{id:A},{id:B}]})
    if(path.endsWith('/copies'))return response([])
    if(path==='status')return response({directory:'test'})
    if(path==='chat/position')return response(true)
    throw new Error('Unexpected '+path)
  })
  const storage=modules['./chatDrafts']=loadDrafts(modules,host)
  const ui=loadPage(modules,host).default.setup({target:A},{expose(){}})
  ui.ready.value=true
  return {service,hub,events,ui,storage,copies,calls,at:path=>calls.filter(c=>c.path===path)}
}

test('A → B → A 加载期间收到发送回执及多次通知，补取新消息并拒绝两次旧读取',async()=>{
  const previous=Promise.withResolvers(),other=Promise.withResolvers(),current=Promise.withResolvers(),ack=Promise.withResolvers()
  const first=page(A,[],'第一条'),latest=page(A,['第一条','模拟回复'])
  const reads=[first,first,previous.promise,current.promise,latest]
  const {ui,service,at,storage}=site(path=>{
    if(path==='chat/'+A)return reads.shift()
    if(path==='chat/'+B)return other.promise
    if(path==='chat/send')return ack.promise
  })
  await service.connect()
  await ui.choose(A)
  await settle()
  assert.equal(at('chat/'+A).length,2)
  const old=ui.refresh()
  await settle()
  const sending=ui.send()
  await settle()
  const d=ui.draft.value
  assert.equal(d.text,'')
  assert.equal(d.busy,true)
  Object.assign(d,{text:'第二条',caret:2,dirty:true})
  const b=ui.choose(B)
  await settle()
  const a=ui.choose(A)
  await settle()
  assert.equal(at('chat/'+A).length,4)
  assert.equal(at('chat/'+B).length,1)
  assert.equal(at('chat/input').length,0)
  ack.resolve({turnId})
  await sending
  await Promise.all([ui.refresh(),ui.refresh(),ui.refresh()])
  current.resolve(first)
  await a
  await settle()
  assert.equal(at('chat/'+A).length,5)
  previous.resolve(page(A,['过时']))
  other.resolve(page(B,['另一会话']))
  await Promise.all([old,b])
  assert.deepEqual(ui.lines.value.map(l=>l.text),['第一条','模拟回复'])
  assert.equal(ui.room.value.id,A)
  assert.equal(ui.draft.value,d)
  assert.equal(d.text,'第二条')
  assert.equal(d.caret,2)
  assert.deepEqual(at('chat/input').map(c=>[c.cmd.conversationId,c.cmd.text,c.cmd.revision]),[[A,'第二条',1]])
  assert.equal(storage.restoreDraft(page(B,[],'B 草稿').input).text,'B 草稿')
})

test('自动重连期间不并发起连，终止后重复点击只有一次启动，恢复时补取当前页',async()=>{
  let latest=page(A)
  const {service,events,hub,ui}=site(path=>path==='chat/'+A?latest:undefined)
  await service.connect()
  await ui.choose(A)
  await settle()
  hub.state='Reconnecting'
  events.reconnecting()
  assert.equal(service.connected.value,false)
  await service.connect()
  assert.equal(hub.starts,1)
  hub.state='Disconnected'
  events.close()
  assert.equal(service.connection.value,'disconnected')
  latest=page(A,['离线期间的回复'])
  const one=service.connect(),two=service.connect()
  assert.equal(one,two)
  await one
  await settle()
  assert.equal(hub.starts,2)
  assert.equal(service.connected.value,true)
  assert.equal(ui.lines.value[0].text,'离线期间的回复')
})

test('恢复副本只读核对，不自动导入或重发，跨会话副本不能查询',async()=>{
  const cmd={operationId:crypto.randomUUID(),messageId:crypto.randomUUID(),conversationId:A,revision:0,text:'原文'}
  const copy={id:crypto.randomUUID(),texts:{session:'previous',text:'下一条',pending:JSON.stringify(cmd)}}
  const {service,ui,at}=site(path=>{
    if(path==='chat/'+A)return page(A,['原文'],'当前草稿')
    if(path.endsWith('/copies'))return [copy]
    if(path==='chat/status')return {state:'committed',turnId}
  })
  await service.connect()
  await ui.choose(A)
  await settle()
  assert.equal(ui.copies.value.length,1)
  assert.equal(at('chat/status').length,0)
  await ui.checkCopy({texts:{pending:JSON.stringify({...cmd,conversationId:B})}})
  await ui.checkCopy(ui.copies.value[0])
  await settle()
  assert.deepEqual(at('chat/status').map(c=>c.cmd),[cmd])
  assert.match(ui.copies.value[0].result,/成功/)
  assert.equal(ui.copies.value[0].texts.text,'下一条')
  assert.equal(ui.draft.value.text,'当前草稿')
  assert.equal(at('chat/send').length,0)
  assert.equal(at('chat/input').length,0)
})

test('同步不抢占历史阅读位置和输入，单次补查期间的通知只合并为一次后续查询',async()=>{
  const waiting=Promise.withResolvers()
  const original=page(A,['首条'],'草稿')
  const latest=page(A,['首条','新回复'])
  const reads=[original,original,waiting.promise,latest]
  const {service,ui,at}=site(path=>path==='chat/'+A?reads.shift():undefined)
  await service.connect()
  await ui.choose(A)
  await settle()
  ui.box.value={scrollTop:126,scrollHeight:3200}
  ui.pinned.value=false
  Object.assign(ui.draft.value,{text:'正在编辑',dirty:true,caret:3})
  const sync=ui.refresh()
  await settle()
  await Promise.all([ui.refresh(),ui.refresh(),ui.refresh()])
  waiting.resolve(original)
  await sync
  await settle()
  assert.equal(at('chat/'+A).length,4)
  assert.equal(ui.lines.value[1].text,'新回复')
  assert.equal(ui.box.value.scrollTop,126)
  assert.equal(ui.pinned.value,false)
  assert.equal(ui.draft.value.text,'正在编辑')
  assert.equal(ui.draft.value.caret,3)
})

test('断网、500、507 和异常响应都保留发送快照，核对成功前不重发',async()=>{
  for(const failure of [
    ()=>{throw new TypeError('断网')},
    ()=>response({code:'chat_rejected',error:'未知'},500),
    ()=>response({error:'写入失败'},507),
    ()=>response({code:'chat_rejected'},400),
    ()=>new Response('{'),
    ()=>({turnId:'broken'}),
    ()=>({turnId:null,estimate:1}),
    ()=>null
  ]){
    let status={state:'committed'}
    const {service,storage,at,copies}=site(path=>path==='chat/send'?failure():path==='chat/status'?status:undefined)
    const d=storage.restoreDraft(page(A,[],'原文').input)
    const submit=intent=>send.submit(d,intent,service.api,storage)
    assert.equal(await submit('send'),false)
    const original=at('chat/send')[0].cmd
    assert.equal(original.text,'原文')
    assert.deepEqual(send.pendingCopy(A,copies.at(-1).pending),original)
    assert.equal(send.pendingCopy(B,copies.at(-1).pending),undefined)
    Object.assign(d,{text:'新内容',caret:1,dirty:true})
    storage.journal(d)
    assert.equal(copies.at(-1).text,'新内容')
    assert.equal(copies.at(-1).caret,'1')
    assert.deepEqual(send.pendingCopy(A,copies.at(-1).pending),original)
    for(const intent of ['send','resend','check'])assert.equal(await submit(intent),false)
    assert.equal(d.checked,false)
    status={state:'unknown'}
    assert.equal(await submit('check'),false)
    assert.equal(d.checked,true)
    assert.equal(at('chat/input').length,0)
    status={state:'committed',turnId}
    assert.equal(await submit('check'),true)
    assert.equal(d.sending,undefined)
    assert.equal(d.text,'新内容')
    assert.equal(at('chat/send').length,1)
    assert.deepEqual(at('chat/status').map(c=>c.cmd),[original,original,original])
    await storage.flushDrafts()
    assert.equal(at('chat/input')[0].cmd.revision,1)
    assert.equal(copies.at(-1),null)
  }
})

test('未知记录只有显式重发才再执行原命令，明确拒绝保留两段文字',async()=>{
  let first=true
  const {service,storage,at,copies}=site(path=>{
    if(path==='chat/status')return {state:'unknown'}
    if(path==='chat/send'){
      if(first){first=false;return response({},500)}
      return response({code:'chat_rejected',error:'会话已归档。'},400)
    }
  })
  const d=storage.restoreDraft(page(A,[],'保留原文').input)
  const submit=intent=>send.submit(d,intent,service.api,storage)
  await submit('send')
  await submit('check')
  assert.equal(at('chat/send').length,1)
  Object.assign(d,{text:'保留后续输入',caret:2,dirty:true})
  await submit('resend')
  await storage.flushDrafts()
  const requests=at('chat/send')
  assert.equal(requests.length,2)
  assert.deepEqual(requests[1].cmd,requests[0].cmd)
  assert.equal(d.sending,undefined)
  assert.equal(d.text,'保留后续输入')
  assert.equal(d.held,'保留原文')
  assert.equal(copies.at(-1).held,'保留原文')
  assert.match(d.notice,/拒绝/)
})

test('草稿请求未确认时冻结原文，费用确认不改发下一条，回复重试不清空输入',async()=>{
  const saved=Promise.withResolvers(),receipt=Promise.withResolvers(),budget=crypto.randomUUID()
  let first=true
  const {service,storage,at,copies}=site((path,cmd)=>{
    if(path==='chat/input' && first){first=false;return saved.promise}
    if(path==='chat/send')return cmd.approved?receipt.promise:cmd.retry?{turnId}:{turnId:null,estimate:5,budget,currency:'CNY'}
  })
  const d=storage.restoreDraft(page(A,[],'旧稿').input)
  d.dirty=true
  void storage.save(d)
  d.text='发送原文'
  const submit=intent=>send.submit(d,intent,service.api,storage)
  const pending=submit('send')
  d.text='后续输入'
  d.caret=2
  d.dirty=true
  await submit('send')
  assert.equal(at('chat/send').length,0)
  saved.resolve({text:'旧稿',revision:1})
  await pending
  assert.equal(d.cost,'5 CNY')
  assert.equal(copies.at(-1).pending,'')
  await submit('check')
  assert.equal(at('chat/status').length,0)
  const confirming=submit('confirm')
  assert.equal(send.pendingCopy(A,copies.at(-1).pending).approved,5)
  receipt.resolve({turnId})
  await confirming
  await storage.flushDrafts()
  const [quoted,approved]=at('chat/send')
  assert.equal(quoted.cmd.revision,1)
  assert.equal(quoted.cmd.text,'发送原文')
  assert.deepEqual(approved.cmd,{...quoted.cmd,approved:5,budget})
  assert.equal(d.text,'后续输入')
  assert.equal(d.revision,3)
  await submit({id:turnId,messageId:quoted.cmd.messageId,canRetry:true})
  assert.equal(at('chat/send')[2].cmd.retry,turnId)
  assert.equal(d.text,'后续输入')
  assert.equal(d.revision,3)
})

test('在线与模拟独立草稿，批准费用只绑定原在线快照，回执丢失只读核对',async()=>{
  const budget=crypto.randomUUID(),cost=crypto.randomUUID(),preview=crypto.randomUUID()
  const {storage,service,at,copies}=site((path,cmd)=>{
    if(path==='chat/send')return cmd.cost?new Response('{}',{status:507}):{turnId:null,estimate:0.5,budget,currency:'CNY'}
    if(path==='chat/cost')return {cost}
    if(path==='chat/status')return {state:'committed',turnId}
  })
  const local=storage.restoreDraft({...page(A,[],'模拟原文').input,mode:'demo'})
  const d=storage.restoreDraft({...page(A,[],'在线原文').input,mode:'online'})
  const submit=intent=>send.submit(d,intent,service.api,storage,preview)
  assert.notEqual(local,d)
  await send.submit(d,'send',service.api,storage)
  assert.equal(at('chat/send').length,0)
  await submit('send')
  assert.equal(d.cost,'0.5 CNY')
  assert.equal(at('chat/cost').length,0)
  send.cancelCost(d,storage)
  await storage.flushDrafts()
  assert.equal(d.text,'在线原文')
  assert.equal(at('chat/send').length,1)
  await submit('send')
  Object.assign(d,{text:'后续输入',caret:2,dirty:true})
  await submit('confirm')
  assert.deepEqual(at('chat/cost')[0].cmd,{preview,estimate:0.5,budget})
  const request=at('chat/send').at(-1).cmd
  assert.equal(request.text,'在线原文')
  assert.equal(request.cost,cost)
  assert.equal(request.mode,'online')
  assert.deepEqual(send.pendingCopy(A,copies.at(-1).pending),request)
  await submit('resend')
  assert.equal(at('chat/send').length,3)
  await submit('check')
  await storage.flushDrafts()
  assert.deepEqual(at('chat/status')[0].cmd,request)
  assert.equal(d.text,'后续输入')
  assert.equal(d.caret,2)
  assert.equal(local.text,'模拟原文')
  assert.equal(at('chat/input').at(-1).cmd.mode,'online')
})

test('在线原操作未查到，二次明确作废，迟到提交仍先核对',async()=>{
  for(const committed of [false,true]){
    const {storage,service,at}=site(path=>{
      if(path==='chat/send')return new Response('{}',{status:500})
      if(path==='chat/status')return at(path).length===1?{state:'unknown'}:{state:'committed',turnId}
      if(path==='chat/withdraw')return committed?{state:'committed',turnId}:{state:'withdrawn'}
    })
    const d=storage.restoreDraft({...page(A,[],'原文').input,mode:'online'})
    const submit=intent=>send.submit(d,intent,service.api,storage,crypto.randomUUID())
    await submit('send')
    await submit('withdraw')
    assert.equal(at('chat/withdraw').length,0)
    await submit('check')
    await submit('resend')
    assert.equal(at('chat/send').length,1)
    await submit('withdraw')
    assert.equal(d.sending,undefined)
    assert.equal(d.text,committed?'':'原文')
    assert.deepEqual(at('chat/withdraw')[0].cmd,at('chat/send')[0].cmd)
    assert.equal(at('chat/status').length,committed?2:1)
  }
})

const loadRequest=compile('ChatRequest.vue')
for(const late of ['旧成功','旧错误','旧超时']){
  test('预览 B 已返回后，'+late+'不能改变发送快照、范围或费用',async()=>{
    const pending=Promise.withResolvers(),timers=[],received=[]
    const host={setTimeout(fn,ms){timers.push({fn,ms});return 0}}
    const options=(name)=>({target:{provider:name,model:'模型'+name},service:'服务'+name,
      grant:{fragments:[name],history:false,relation:'',environment:false},available:[{key:name,text:'资料'+name}]})
    const view=(name)=>({id:name,expires:new Date(Date.now()+300000).toISOString(),
      materials:['资料'+name],address:'https://'+name+'.invalid/v1',quote:{estimate:name==='A'?1:2},
      payload:{model:'模型'+name,text:'输入'+name}})
    let current='A',ready
    const modules={vue:{...vue,onBeforeUnmount(){}},'@lucide/vue':{},'./service':{
      connected:vue.ref(true),api:async(path,body)=>{
        if(path==='chat/options')return options(current)
        assert.equal(path,'chat/preview')
        received.push(body.text)
        return body.text==='输入A'?pending.promise:view('B')
      }
    }}
    const props=vue.reactive({room:{id:A},text:'输入A',revision:0,locked:false})
    const ui=loadRequest(modules,host).default.setup(props,{expose(){},emit(event,id){if(event==='ready')ready=id}})
    await settle()
    const slow=timers.at(-1).fn()
    assert.deepEqual(received,['输入A'])
    if(late==='旧超时'){
      pending.resolve(view('A'))
      await slow
      assert.equal(ready,'A')
    }
    const expire=timers.at(-1)
    current='B'
    props.text='输入B'
    await ui.load()
    await vue.nextTick()
    await timers.at(-1).fn()
    assert.deepEqual(received,['输入A','输入B'])
    assert.equal(ready,'B')
    if(late==='旧成功')pending.resolve(view('A'))
    if(late==='旧错误')pending.reject(new Error('已过期'))
    if(late==='旧超时'){assert.ok(expire.ms>180);expire.fn()}
    await slow
    assert.equal(ui.error.value,'')
    assert.equal(ui.loading.value,false)
    assert.equal(ui.modelName.value,'模型B')
    assert.equal(ui.options.value.service,'服务B')
    assert.deepEqual(ui.fragments.value,['B'])
    assert.equal(ui.preview.value.id,'B')
    assert.deepEqual(ui.preview.value.materials,['资料B'])
    assert.equal(ui.preview.value.quote.estimate,2)
    const posts=[]
    const d={mode:'online',text:props.text,conversationId:A,revision:0,dirty:false}
    await send.submit(d,'send',async(path,body)=>{posts.push([path,body]);return {turnId}},
      {save:async()=>true,journal(){}},ready)
    assert.deepEqual(posts.map(([path,c])=>[path,c.preview,c.text]),[['chat/send','B','输入B']])
  })
}

test('重生成复用原提问，独立草稿不清空，丢回执后只读核对',async()=>{
  const {storage,service,at,copies}=site(path=>{
    if(path==='chat/send')return new Response('{}',{status:507})
    if(path==='chat/status')return {state:'committed',turnId}
  })
  const d=storage.restoreDraft({...page(A,[],'下一条').input,mode:'online'})
  const rewrite={messageId:crypto.randomUUID(),version:2,history:3,last:11}
  const intent={id:crypto.randomUUID(),messageId:crypto.randomUUID(),rewrite}
  await send.submit(d,intent,service.api,storage,crypto.randomUUID())
  const cmd=at('chat/send')[0].cmd
  assert.deepEqual(cmd.rewrite,rewrite)
  assert.equal(cmd.text,'')
  assert.equal(cmd.retry,undefined)
  assert.equal(cmd.messageId,intent.messageId)
  assert.deepEqual(send.pendingCopy(A,copies.at(-1).pending),cmd)
  await send.submit(d,'check',service.api,storage)
  assert.equal(d.revision,0)
  assert.equal(d.text,'下一条')
  assert.equal(at('chat/send').length,1)
  assert.deepEqual(at('chat/status')[0].cmd,cmd)
})
test('沉浸式按现有标记区分动作、场景、对白，原文和格式保持',()=>{
  const text='【渡口】（看向远处）船来了。\n*挥手*<script>无执行</script>'
  const parts=chat.performanceParts(text)
  assert.deepEqual(parts.map(s=>s.kind),['scene','action','dialogue','action','dialogue'])
  assert.equal(parts.map(s=>s.value).join(''),text)
  assert.equal(chat.performanceParts('【未闭合')[0].kind,'dialogue')
})
