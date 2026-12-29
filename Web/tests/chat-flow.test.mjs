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
  const modules={vue:{...vue,onMounted(){},onBeforeUnmount(){}},'./chat':chat,'./chatSend':send,'./OpenGroup.vue':{},'./CrossGroup.vue':{},'./GroupSpace.vue':{},'./GroupSettings.vue':{},'./GroupReply.vue':{},'./GroupHistory.vue':{},'./ZoomImage.vue':{},'./ChatRequest.vue':{},'./ChatRevisions.vue':{},
    './ArchiveDialog.vue':{},'@microsoft/signalr':{HubConnectionBuilder,HttpTransportType:{},LogLevel:{},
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

test('群聊快切、延迟回包、后续输入与私聊端点隔离',async()=>{
  const hold=Promise.withResolvers(),ack=Promise.withResolvers()
  const group=(id,text='')=>{
    const data=page(id,[],text)
    Object.assign(data.room,{group:true,detail:{stamp:id}})
    data.input.mode='group'
    return data
  }
  let reads=0
  const {ui,service,at}=site((path,cmd)=>{
    if(path==='chat/list')return {items:[],groups:[{id:A,group:true},{id:B,group:true}]}
    if(path==='groups/'+A)return ++reads===2?hold.promise:group(A,'原稿')
    if(path==='groups/'+B)return group(B,'乙群')
    if(path==='groups/send')return ack.promise
    if(path==='groups/input')return {...cmd,revision:cmd.revision+1}
    if(path==='groups/position')return true
  })
  await service.connect()
  ui.rooms.value=[{id:A,group:true},{id:B,group:true}]
  await ui.choose(A)
  await settle()
  const first=ui.draft.value,posting=ui.send()
  await settle()
  await ui.send()
  Object.assign(first,{text:'下一条',caret:3,dirty:true})
  await ui.choose(B)
  await settle()
  assert.equal(at('groups/send').length,1)
  const sent=at('groups/send')[0].cmd
  assert.equal(sent.stamp,A)
  ack.resolve({id:sent.messageId})
  hold.resolve(group(A,'过期'))
  await posting
  await settle()
  assert.equal(ui.room.value.id,B)
  assert.equal(ui.draft.value.text,'乙群')
  assert.equal(at('groups/input').at(-1).cmd.text,'下一条')
  assert.equal(at('chat/input').length+at('chat/send').length,0)
})

test('丢回包只读核实群消息，错误消息号不能确认',async()=>{
  const cmd={mode:'group',conversationId:A,operationId:crypto.randomUUID(),messageId:B,text:'早安',stamp:'1',revision:0}
  const calls=[]
  const post=async(path,body)=>{calls.push(path);assert.deepEqual(body,cmd);return {state:'committed',id:calls.length===1?A:B}}
  assert.equal((await send.checkSend(post,cmd)).state,'unavailable')
  assert.equal((await send.checkSend(post,cmd)).state,'committed')
  assert.deepEqual(calls,['groups/status','groups/status'])
})

for(const group of [false,true]){
  test((group?'群聊':'私聊')+'已归档直达只读，不动草稿、未读和锚点，恢复后不重发',async()=>{
    const route=group?'groups/':'chat/'
    let locked=true
    const list=()=>({id:A,group,label:'听雨阁',world:'九州',branch:'生活',archived:locked,ownArchived:locked,unread:1,display:{pinned:true}})
    const {ui,at,service,calls}=site(path=>{
      if(path==='chat/list')return group?{items:[],groups:[list()]}:{items:[list()]}
      if(path===route+A){
        const data=page(A,['之前的回复'],'别忘了带伞')
        Object.assign(data.room,list(),{visibleLast:1,archiveReason:locked?'会话已归档':null})
        if(group){data.room.detail={stamp:'new'};data.input.mode='group'}
        data.input.revision=3
        return data
      }
    })
    await service.connect()
    await nextFrame()
    await ui.choose(A)
    await nextFrame()
    ui.query.value='听雨'
    assert.equal(ui.shown.value.length,0)
    ui.filter.value='已归档'
    assert.deepEqual(ui.shown.value.map(r=>r.id),[A])
    assert.equal(ui.lines.value[0].text,'之前的回复')
    assert.equal(ui.draft.value.text,'别忘了带伞')
    await ui.send()
    await ui.markRead()
    ui.configure()
    await ui.applyDisplay()
    ui.leave()
    assert.equal(calls.some(c=>c.cmd!==undefined),false)
    locked=false
    await ui.applied({id:A,action:'restore'})
    await nextFrame()
    assert.equal(ui.filter.value,'全部')
    assert.equal(ui.room.value.archived,false)
    assert.equal(ui.draft.value.text,'别忘了带伞')
    assert.equal(ui.room.value.unread,1)
    assert.equal(at(route+'send').length,0)
    assert.equal(at(route+'position').length,0)
    assert.equal(at(route+'read').length,0)
    assert.equal(at(route+'input').length,0)
    assert.equal(at('groups/respond').length,0)
    async function nextFrame(){await settle();await settle()}
  })
}

test('原会话被删除后撤下正文，重连不跳转到同名对象',async()=>{
  let removed=false
  const {ui,service,at}=site(path=>{
    if(path==='chat/list')return {items:removed?[{id:B,label:'同名'}]:[{id:A,label:'同名'}]}
    if(path==='chat/'+A)return page(A,['旧历史'])
  })
  await service.connect()
  await ui.choose(A)
  await settle()
  removed=true
  await ui.refresh()
  await ui.refresh()
  assert.equal(ui.room.value,undefined)
  assert.equal(ui.draft.value,undefined)
  assert.deepEqual(ui.lines.value,[])
  assert.equal(at('chat/'+B).length,0)
})

test('归档后立即恢复使旧的费用确认失效，保存下一条供手动核对',async()=>{
  const {storage,copies,calls}=site(()=>{})
  for(const mode of ['online','demo']){
    const original={...page(A,[],'初稿').input,mode}
    const old=storage.restoreDraft(original)
    Object.assign(old,{text:'下一条',dirty:true,sending:{text:'初稿',approved:2},cost:'2 CNY'})
    const restored=storage.restoreDraft({...original,revision:1})
    assert.equal(restored.text,'初稿')
    assert.equal(restored.held,'下一条')
    assert.equal(restored.sending,undefined)
    assert.equal(restored.cost,undefined)
    assert.equal(copies.at(-1).held,'下一条')
    await storage.save(old)
    await storage.flushDrafts()
    assert.equal(calls.length,0)
  }
})

test('旧窗口正在编辑时收到归档通知，旧输入不会覆盖新修订',async()=>{
  const {storage,calls}=site(()=>{})
  const row=page(A,[],'已保存').input
  const old=storage.restoreDraft(row)
  Object.assign(old,{text:'未保存',dirty:true})
  const current=storage.restoreDraft({...row,revision:2},true)
  await storage.save(old)
  await storage.flushDrafts()
  assert.equal(current.text,'已保存')
  assert.equal(current.held,'未保存')
  assert.equal(calls.length,0)
})

test('群设置通知保留旧页、当前输入和核对窗口的组件实例',async()=>{
  let version=1
  const {ui,at,service}=site(path=>{
    if(path==='chat/list')return {items:[],groups:[{id:A,group:true}]}
    if(path==='groups/'+A){
      const data=page(A,['新页'],'草稿')
      Object.assign(data.room,{group:true,history:version,detail:{stamp:String(version)}})
      data.input.mode='group'
      return data
    }
    if(path==='groups/position')return true
  })
  await service.connect()
  ui.rooms.value=[{id:A,group:true}]
  await ui.choose(A)
  await settle()
  const draft=ui.draft.value
  ui.lines.value.unshift({id:'past',sequence:0,text:'前页'})
  version=2
  await ui.refresh()
  await settle()
  assert.equal(ui.room.value.history,2)
  assert.equal(ui.draft.value,draft)
  assert.equal(ui.lines.value[0].text,'前页')
  assert.equal(at('groups/'+A+'/copies').length,1)
  assert.equal(at('groups/respond').length,0)
})

test('群内停止只绑定当前群和轮次，快切不会发起或停止别的群',async()=>{
  const pending=Promise.withResolvers()
  const {ui,service,at}=site(path=>{
    if(path==='chat/list')return {items:[],groups:[{id:A,group:true},{id:B,group:true}]}
    if(path==='groups/'+A || path==='groups/'+B){
      const id=path.slice(7)
      const data=page(id,['甲'],id===A?'后续':'乙稿')
      Object.assign(data.room,{group:true,detail:{stamp:id,round:id===A?{id:turnId,state:'sending'}:null}})
      data.input.mode='group'
      return data
    }
    if(path==='groups/stop')return pending.promise
    if(path==='groups/position')return true
  })
  await service.connect()
  ui.rooms.value=[{id:A,group:true},{id:B,group:true}]
  await ui.choose(A)
  await settle()
  assert.equal(ui.waiting.value,true)
  const done=ui.stop()
  await ui.choose(B)
  pending.resolve(true)
  await done
  await settle()
  assert.deepEqual(at('groups/stop').map(c=>c.cmd),[{conversationId:A,roundId:turnId}])
  assert.equal(ui.room.value.id,B)
  assert.equal(ui.draft.value.text,'乙稿')
  assert.equal(at('groups/respond').length+at('chat/stop').length,0)
})
const loadCross=compile('CrossGroup.vue')
function wizard(api){
  const ui=loadCross({vue,'./service':{api,connected:vue.ref(true)}},{}).default.setup({},{expose(){},emit(){}})
  ui.dialog.value={showModal(){},close(){}}
  return ui
}
const crossPlan=()=>({path:'new',worldId:null,branchId:null,stamp:'first',mode:'remote',home:null,
  places:[{id:'gate',title:'南门'}],me:{source:null,name:'我'},
  people:[A,B].map(id=>({id,name:'沈清霜',edition:1,environment:'gate'}))})

test('跨界同名按来源独立选择，重取已变化的来源只移除失效成员',async()=>{
  const data=crossPlan()
  const ui=wizard(async path=>path==='groups/spaces'?[]:structuredClone(data))
  await ui.open()
  ui.name.value='星桥'
  data.people.forEach(ui.toggle)
  assert.equal(ui.ready.value,true)
  ui.members.value[0].intro.period='少女'
  ui.members.value[1].intro.period='成年'
  ui.members.value[0].pick.showArt=true
  ui.label.value='两个清霜'
  data.people.pop()
  data.stamp='second'
  await ui.load('new',true)
  assert.equal(ui.ready.value,false)
  assert.equal(ui.members.value.length,1)
  assert.equal(ui.members.value[0].intro.period,'少女')
  assert.equal(ui.members.value[0].pick.showArt,false)
  assert.equal(ui.label.value,'两个清霜')
  assert.equal(ui.name.value,'星桥')
})

test('跨界建群双击和丢回包核对使用同一份已确认内容，未知结果不自动重发',async()=>{
  const calls=[]
  const data=crossPlan()
  const ui=wizard(async(path,cmd)=>{
    if(path==='groups/spaces')return []
    if(path.startsWith('groups/cross?'))return data
    calls.push([path,JSON.parse(JSON.stringify(cmd))])
    if(path==='groups/cross-preview')return {proof:'bound'}
    if(path==='groups/cross-open')throw new Error('lost')
    return {state:'unknown'}
  })
  await ui.open()
  data.people.forEach(ui.toggle)
  ui.name.value='星桥'
  ui.label.value='清霜'
  ui.origin.value='初见'
  await ui.confirm()
  await Promise.all([ui.confirm(),ui.confirm()])
  assert.equal(ui.pending.value,true)
  await ui.confirm()
  assert.equal(ui.pending.value,false)
  assert.deepEqual(calls.map(c=>c[0]),['groups/cross-preview','groups/cross-open','groups/cross-status'])
  assert.deepEqual(calls[1][1],calls[2][1])
  assert.equal(calls[2][1].proof,'bound')
})

test('跨界等待预览时输入改变，旧结果不能进入确认页或用于建群',async()=>{
  const pending=Promise.withResolvers()
  const data=crossPlan(),calls=[]
  const ui=wizard(async(path,cmd)=>{
    if(path==='groups/spaces')return []
    if(path.startsWith('groups/cross?'))return data
    calls.push([path,cmd.origin])
    if(calls.length===1)return pending.promise
    return {proof:'updated'}
  })
  await ui.open()
  data.people.forEach(ui.toggle)
  ui.name.value='星桥'
  ui.label.value='清霜'
  ui.origin.value='修改前的缘起'
  const waiting=ui.confirm()
  ui.origin.value='确认公开的缘起'
  pending.resolve({proof:'old'})
  await waiting
  assert.equal(ui.review.value,undefined)
  assert.match(ui.error.value,/重新预览/)
  await ui.confirm()
  assert.deepEqual(calls,[['groups/cross-preview','修改前的缘起'],['groups/cross-preview','确认公开的缘起']])
  assert.equal(ui.review.value.proof,'updated')
})

test('跨界搜索不匹配成员资料、私聊草稿、群内发言或作者动机',()=>{
  const group={id:A,label:'两座南门',world:'星桥',branch:'默认生活',recent:'未公开暗号',
    detail:{members:[{period:'未公开暗号'}],motive:'未公开暗号'},draft:'未公开暗号'}
  assert.deepEqual(chat.visibleRooms([group],'未公开暗号'),[])
  assert.deepEqual(chat.visibleRooms([group],'星桥'),[group])
})

// 群回应与历史复用上面的组件加载器。只有本次测试显式释放的回包可以进入控制流。
const loadReply=compile('GroupReply.vue'),loadHistory=compile('GroupHistory.vue')
const loadOperations=compile('groupOperations.ts'),loadPricing=compile('modelSettings.ts')
const receiver={provider:crypto.randomUUID(),model:'演员一'}
const receiver2={provider:crypto.randomUUID(),model:'演员二'}
function groupPreview(target=receiver,over=false){
  const online=!chat.sameTarget(target,chat.demoTarget)
  return {id:crypto.randomUUID(),conversationId:A,inputId:B,proof:crypto.randomUUID(),estimate:0.01,currency:'CNY',
    mode:online?'online':'demo',expires:new Date(Date.now()+300000).toISOString(),reminder:over?0:0.01,confirmCost:over,
    quote:{request:{...target,input:80,output:100},estimate:0.01,needsConfirmation:over,budgetRevision:'quote'},
    messages:[{role:'user',content:'明天在哪座南门？'}],actors:[turnId],excluded:[],sequences:[]}
}
function groupSite(handler){
  const connected=vue.ref(true),calls=[],events=[],loading=[],timers=new Map()
  const ops=loadOperations({vue})
  const line={id:B,label:'女骑士',senderId:turnId,sequence:2,version:1,channel:'online',originalTarget:receiver,text:'在南门。'}
  const props=vue.reactive({id:A,disabled:false,draftRevision:0,locked:false,lines:[line],room:{id:A,last:3,history:1},
    detail:{stamp:'one',round:null,members:[],canReply:true,routes:{models:[{target:receiver,service:'合成服务'}],
      effective:chat.demoTarget,excluded:[],off:false}}})
  props.room.detail=props.detail
  const api=(path,cmd)=>{
    const data=cmd?JSON.parse(JSON.stringify(cmd)):null
    calls.push([path,data])
    return handler(path,data)
  }
  const modules={vue:{...vue,onBeforeUnmount:fn=>loading.push(fn)},'./service':{api,connected},'./chat':chat,
    './modelSettings':loadPricing({}),'./groupOperations':ops}
  const host={setTimeout(fn){const id=crypto.randomUUID();timers.set(id,fn);return id}}
  const mount=(load,others=props)=>{
    const ui=load(modules,host).default.setup(others,{expose(){},emit:(...args)=>events.push(args)})
    ui.dialog.value={open:false,showModal(){this.open=true},close(){this.open=false}}
    return ui
  }
  return {props,connected,ops,calls,events,timers,at:path=>calls.filter(([p])=>p===path).map(([,c])=>c),
    reply:()=>mount(loadReply),history:()=>mount(loadHistory),leave:()=>loading.forEach(f=>f())}
}

test('在线群回应在阈值相等时仅批准范围，双击只提交一次且不携带草稿',async()=>{
  const ack=Promise.withResolvers(),p=groupPreview()
  const s=groupSite(path=>path==='groups/preview'?p:ack.promise),ui=s.reply()
  await ui.open(true)
  assert.deepEqual(s.calls,[['groups/preview',{conversationId:A,once:receiver,history:false,stream:false}]])
  assert.equal(ui.preview.value.id,p.id)
  const first=ui.start()
  await ui.start()
  const [sent]=s.at('groups/respond')
  assert.deepEqual(sent,{conversationId:A,inputId:B,operationId:sent.operationId,proof:p.proof,confirmCost:false,approve:true})
  ack.resolve({state:'committed',id:sent.operationId})
  await first
  assert.equal(s.at('groups/cost').length,0)
  assert.equal(s.at('groups/respond').length,1)
  assert.equal(ui.dialog.value.open,false)
  assert.equal(s.ops.responseChecks.size,0)
})

test('拒绝超额、重复点击批准范围、取消后重新预览分别验证零请求与一笔请求',async()=>{
  const cost=Promise.withResolvers(),previews=[groupPreview(receiver,true),groupPreview(receiver,true)]
  let i=0
  const s=groupSite((path,cmd)=>{
    if(path==='groups/preview')return previews[i++]
    if(path==='groups/cost')return cost.promise
    if(path==='groups/respond')return {state:'committed',id:cmd.operationId}
    throw new Error(path)
  }),ui=s.reply()
  await ui.open(true)
  await ui.start()
  await ui.start()
  assert.equal(ui.costStep.value,true)
  ui.close()
  assert.deepEqual(s.at('groups/dismiss'),[{conversationId:A,id:previews[0].id}])
  assert.equal(s.calls.length,2)
  await ui.open(true)
  await ui.start(true)
  assert.equal(s.calls.length,3)
  await ui.start()
  const pending=ui.start(true)
  await ui.start(true)
  assert.deepEqual(s.at('groups/cost'),[{preview:previews[1].id,estimate:0.01,budget:'quote'}])
  assert.deepEqual(s.at('groups/respond'),[])
  cost.resolve({id:turnId})
  await pending
  const [cmd]=s.at('groups/respond')
  assert.equal(cmd.cost,turnId)
  assert.equal(cmd.approve,true)
  assert.equal(cmd.proof,previews[1].proof)
  assert.deepEqual(s.calls.map(c=>c[0]),['groups/preview','groups/dismiss','groups/preview','groups/cost','groups/respond'])
})

for(const stage of ['断连','群资料变化','输入变更','离开页面','预览到期']){
  test('群费用批准等待时'+stage+'，迟到回包不能请求回应',async()=>{
    const held=Promise.withResolvers(),s=groupSite(path=>path==='groups/preview'?groupPreview(receiver,true):held.promise),ui=s.reply()
    await ui.open(true)
    await ui.start()
    const cost=ui.start(true)
    assert.equal(s.at('groups/cost').length,1)
    if(stage==='断连'){s.connected.value=false;await vue.nextTick();s.connected.value=true}
    if(stage==='群资料变化')s.props.detail.stamp='revoked'
    if(stage==='输入变更')s.props.draftRevision++
    if(stage==='离开页面')s.leave()
    if(stage==='预览到期')for(const fire of s.timers.values())fire()
    await vue.nextTick()
    held.resolve({id:B})
    await cost
    assert.equal(s.at('groups/respond').length,0)
    assert.equal(ui.preview.value,undefined)
    assert.equal(ui.costStep.value,false)
  })
}

test('第一份预览晚到、第二份出错、第三份成功，只能批准最新目标和历史范围',async()=>{
  const first=Promise.withResolvers(),second=Promise.withResolvers(),last=groupPreview(receiver2)
  const replies=[first.promise,second.promise,last]
  const s=groupSite((path,cmd)=>path==='groups/preview'?replies.shift():{state:'committed',id:cmd.operationId}),ui=s.reply()
  const opening=ui.open(true)
  ui.history.value=true
  const changing=ui.review()
  ui.selected.value=receiver2
  await ui.review()
  first.resolve(groupPreview())
  second.reject(new Error('旧配置错误'))
  await Promise.all([opening,changing])
  assert.equal(ui.preview.value.id,last.id)
  assert.equal(ui.error.value,'')
  assert.deepEqual(s.at('groups/preview').at(-1),{conversationId:A,once:receiver2,history:true,stream:false})
  await ui.start()
  assert.equal(s.at('groups/respond')[0].proof,last.proof)
})

test('旧目标已不可用，预览不能静默改为另一个模型或本机模拟',async()=>{
  const s=groupSite(()=>groupPreview()),ui=s.reply()
  s.props.detail.routes.effective=receiver2
  await vue.nextTick()
  await ui.open(true)
  assert.equal(ui.preview.value,undefined)
  assert.ok(ui.error.value)
  await ui.start()
  assert.equal(s.at('groups/respond').length,0)
  assert.equal(s.at('groups/preview')[0].once,null)
})

test('本地模拟响应回包丢失，切群再回后只查原号，未查到时也不重发',async()=>{
  const s=groupSite((path,cmd)=>{
    if(path==='groups/preview')return groupPreview(chat.demoTarget)
    if(path==='groups/respond')throw new Error('lost')
    if(path==='groups/response-status')return {state:'unknown'}
    throw new Error(path)
  }),ui=s.reply()
  await ui.open()
  await ui.start()
  const [cmd]=s.at('groups/respond')
  assert.equal(cmd.approve,false)
  ui.close()
  s.leave()
  const back=s.reply()
  await back.open()
  await back.start()
  await back.check()
  assert.deepEqual(s.at('groups/response-status'),[cmd])
  assert.equal(s.at('groups/respond').length,1)
  assert.equal(s.at('groups/dismiss').length,0)
  assert.ok(back.error.value.includes('没有重发'))
})

test('失败后显式重试绑定原轮，不新增本人消息或自动计费',async()=>{
  const s=groupSite(()=>groupPreview()),ui=s.reply()
  s.props.detail.round={id:turnId,inputId:B,state:'failed',retryable:true,mode:'online',charge:'pending',estimate:0.01,currency:'CNY'}
  await vue.nextTick()
  assert.match(ui.progress.value,/待核对/)
  assert.equal(s.calls.length,0)
  await ui.open(true)
  assert.equal(s.at('groups/preview')[0].retry,turnId)
  assert.equal(s.calls.length,1)
  ui.close()
})

const historyTarget={messageId:B,version:1,history:1,last:3}
const editions=[{version:1,text:'在南门。',current:true}]
function candidateSite(handle,alt={roundId:turnId,target:historyTarget,text:'我在白塔城南门。'}){
  const s=groupSite((path,cmd)=>{
    if(path.endsWith('/messages/'+B))return {trigger:A,editions}
    if(path.endsWith('/candidate'))return {item:alt}
    return handle(path,cmd)
  })
  s.props.detail.round={id:turnId,state:'candidate',rewrite:B}
  return s
}
test('重生成按原服务、群、原消息和版本预览，不能把后来草稿或新目标带入',async()=>{
  const s=groupSite(path=>path.endsWith('/messages/'+B)?{trigger:A,editions}:groupPreview())
  s.props.detail.routes.effective=receiver2
  const history=s.history()
  await history.open(s.props.lines[0])
  history.generate()
  const [action,edit]=s.events[0]
  assert.equal(action,'generate')
  const reply=s.reply()
  reply.generate(edit)
  await settle()
  assert.deepEqual(s.at('groups/preview'),[{conversationId:A,once:receiver,rewrite:historyTarget,history:false,stream:false}])
  assert.equal(s.at('groups/respond').length,0)
  reply.close()
})
test('本人和已停用消息不给重生成，取消删除影响不修订',async()=>{
  const s=groupSite(path=>path.endsWith('/messages/'+B)?{editions}:{confirmation:'impact',inputs:1,replies:2,invalidates:true})
  const history=s.history()
  await history.open({...s.props.lines[0],mine:true})
  history.generate()
  assert.equal(s.events.length,0)
  await history.revise()
  assert.equal(history.impact.value.replies,2)
  assert.equal(history.impact.value.invalidates,true)
  history.close()
  await history.retired(B,'旧称呼')
  history.generate()
  assert.equal(history.target.value,undefined)
  assert.equal(s.at('groups/revise').length,0)
  assert.equal(s.events.length,0)
})
test('群候选同一批采纳只替换目标，影响和回执绑定原号，重复点击不再执行',async()=>{
  const request=Promise.withResolvers()
  const s=candidateSite((path,cmd)=>{
    if(path==='groups/impact')return {confirmation:'impact',inputs:0,replies:1,invalidates:false}
    if(path==='groups/revise')return request.promise
    if(path==='groups/revision-status')return {state:'committed'}
    throw new Error(path)
  }),ui=s.history()
  await ui.compare()
  assert.equal(ui.candidate.value.text,'我在白塔城南门。')
  assert.equal(ui.record.value.editions[0].text,'在南门。')
  await ui.revise(true)
  assert.equal(ui.impact.value.replies,1)
  assert.equal(s.at('groups/revise').length,0)
  const sending=ui.revise()
  await ui.revise()
  request.reject(new Error('lost'))
  await sending
  const [edit]=s.at('groups/impact')
  assert.equal(edit.candidate,turnId)
  assert.deepEqual(edit.target,historyTarget)
  assert.deepEqual(s.at('groups/revise'),[{...edit,confirmation:'impact'}])
  ui.close()
  const back=s.history()
  await back.check()
  assert.deepEqual(s.at('groups/revision-status'),s.at('groups/revise'))
  assert.equal(s.ops.revisionChecks.size,0)
  assert.equal(s.at('groups/respond').length,0)
})
test('候选文件暂不可用、目标错版和错轮都不能展示或采纳，仍可放弃',async()=>{
  for(const item of [null,{roundId:A,target:historyTarget,text:'错轮'},{roundId:turnId,target:{...historyTarget,version:2},text:'错版'}]){
    const s=candidateSite(path=>path==='groups/discard',item),ui=s.history()
    await ui.compare()
    assert.equal(ui.candidate.value,undefined)
    await ui.revise(true)
    assert.deepEqual(s.at('groups/impact'),[])
    await ui.discard()
    assert.deepEqual(s.at('groups/discard'),[{conversationId:A,roundId:turnId}])
    assert.deepEqual(s.at('groups/respond'),[])
  }
})
test('等待影响预览时群变更，迟到的无影响返回不能发起采纳',async()=>{
  const impact=Promise.withResolvers(),s=candidateSite(()=>impact.promise),ui=s.history()
  await ui.compare()
  const first=ui.revise(true)
  s.props.detail.stamp='new'
  await vue.nextTick()
  impact.resolve({confirmation:null,inputs:0,replies:0,invalidates:false})
  await first
  assert.equal(ui.dialog.value.open,false)
  assert.equal(ui.record.value,undefined)
  assert.deepEqual(s.at('groups/revise'),[])
})
test('群编辑修订重载失效页，保留草稿；资料变更仍可保留已读前页',async()=>{
  let edit=0
  const {ui,service,at}=site(path=>{
    if(path==='chat/list')return {groups:[{id:A,group:true}],items:[]}
    if(path==='groups/'+A){
      const data=page(A,[edit?'新版':'原话'],'下一条')
      Object.assign(data.room,{group:true,history:1+edit,editRevision:edit,detail:{stamp:String(edit)}})
      data.input.mode='group'
      return data
    }
  })
  await service.connect()
  ui.rooms.value=[{id:A,group:true}]
  await ui.choose(A)
  await settle()
  ui.lines.value.unshift({id:B,text:'停用消息',sequence:0})
  edit=1
  await ui.refresh()
  await settle()
  assert.deepEqual(ui.lines.value.map(m=>m.text),['新版'])
  assert.equal(ui.draft.value.text,'下一条')
  assert.equal(at('groups/'+A+'/copies').length,2)
  assert.equal(at('groups/respond').length,0)
})

test('群与私聊独立保存排列、沉浸式、置顶和静音，收起私聊人物不影响群空间',async()=>{
  const defaults={left:true,immersive:false,pinned:false,muted:false}
  const saved={...defaults},personal={left:false,immersive:false,pinned:false,muted:false}
  const {ui,service,at}=site((path,cmd)=>{
    if(path==='chat/list')return {items:[{id:B,display:personal}],groups:[{id:A,group:true,display:saved}]}
    if(path==='groups/'+A){
      const data=page(A)
      Object.assign(data.room,{group:true,display:saved,detail:{stamp:'a'}})
      data.input.mode='group'
      return data
    }
    if(path==='chat/'+B){
      const data=page(B)
      data.room.display=personal
      return data
    }
    if(path==='groups/display'){Object.assign(saved,cmd.display);return true}
    if(path==='groups/position')return true
  })
  await service.connect()
  await settle()
  ui.rooms.value=[{id:A,group:true},{id:B}]
  ui.root.value={clientWidth:1200}
  await ui.choose(A)
  await settle()
  ui.configure()
  assert.deepEqual(ui.display.value,defaults)
  const chosen={left:false,immersive:true,pinned:true,muted:true}
  ui.display.value=chosen
  await ui.applyDisplay()
  await settle()
  assert.deepEqual(at('groups/display').map(c=>c.cmd),[{conversationId:A,display:chosen}])
  assert.equal(at('chat/display').length,0)
  await ui.choose(B)
  ui.closeArt()
  assert.equal(ui.hide.value,true)
  assert.deepEqual(ui.room.value.display,personal)
  await ui.choose(A)
  assert.equal(ui.hide.value,false)
  assert.deepEqual(ui.room.value.display,chosen)
  assert.equal(at('groups/respond').length,0)
})

const loadGroupSettings=compile('GroupSettings.vue')
function settingsForm(){
  const calls=[]
  const form={stamp:'original',conversationId:A,label:'听雨阁',origin:'门前小聚',model:'inherit',
    members:[A,B,turnId].map(source=>({source,label:'同行',medium:'传音符',motive:'仅作者'}))}
  const api=async(path,cmd)=>{
    calls.push([path,cmd && JSON.parse(JSON.stringify(cmd))])
    if(path.endsWith('/settings'))return {form,routes:{models:[{target:receiver,service:'示例服务'}]}}
    if(path==='groups/change')return {state:'committed',id:cmd.operationId}
    if(path.endsWith('/revoke'))return true
    throw new Error(path)
  }
  const ui=loadGroupSettings({vue,'./service':{api,connected:vue.ref(true)},'./chat':chat}).default
    .setup({id:A},{expose(){},emit(){}})
  ui.dialog.value={open:false,showModal(){this.open=true},close(){this.open=false}}
  return {calls,ui}
}
test('群默认目标必须显式选中，撤回选择不残留在线目标，不同设置均不调用演员',async()=>{
  const {ui,calls}=settingsForm()
  await ui.open()
  ui.form.value.model='online'
  await ui.save()
  ui.form.value.defaultTarget=receiver2
  await ui.save()
  assert.equal(calls.length,1)
  ui.form.value.defaultTarget=receiver
  await ui.save()
  assert.deepEqual(calls[1][1].defaultTarget,receiver)
  assert.equal(ui.form.value,undefined)
  await ui.open()
  ui.form.value.defaultTarget=receiver
  ui.form.value.model='demo'
  await ui.save()
  assert.equal(calls[3][1].defaultTarget,null)
  assert.equal(calls[3][1].model,'demo')
  assert.deepEqual(calls.map(c=>c[0]),['groups/'+A+'/settings','groups/change','groups/'+A+'/settings','groups/change'])
})
test('群历史撤权须独立确认，未保存的群资料不随之提交',async()=>{
  const {ui,calls}=settingsForm()
  await ui.open()
  ui.form.value.origin='不保存'
  await ui.revoke()
  assert.equal(calls.length,1)
  ui.revoking.value=true
  await ui.revoke()
  assert.deepEqual(calls.slice(1),[['groups/'+A+'/revoke',{}]])
  assert.equal(ui.dialog.value.open,false)
  assert.equal(ui.form.value,undefined)
})

test('群候选临时读取失败后原轮重新核对，不恢复失效回包',async()=>{
  let reads=0
  const last=Promise.withResolvers()
  const s=groupSite(path=>{
    if(path.endsWith('/messages/'+B))return {trigger:A,editions}
    if(path.endsWith('/candidate')){
      if(++reads===1)throw new Error('文件暂不可读')
      return last.promise
    }
    throw new Error(path)
  })
  s.props.detail.round={id:turnId,state:'candidate',rewrite:B}
  const ui=s.history()
  await ui.compare()
  assert.match(ui.message.value,/暂不可读/)
  assert.equal(ui.candidate.value,undefined)
  const pending=ui.compare()
  await settle()
  assert.equal(reads,2)
  s.props.detail.round.state='stale'
  await vue.nextTick()
  last.resolve({item:{roundId:turnId,target:historyTarget,text:'失效候选'}})
  await pending
  assert.equal(ui.dialog.value.open,false)
  assert.equal(ui.candidate.value,undefined)
  assert.equal(s.at('groups/respond').length,0)
})

test('关闭预览只释放未用票据，拒绝超额和撤销失败均不恢复批准或重发',async()=>{
  const item=groupPreview(receiver,true)
  const s=groupSite(path=>{
    if(path==='groups/preview')return item
    throw new Error('撤销回执丢失')
  }),ui=s.reply()
  await ui.open(true)
  await ui.start()
  ui.close()
  ui.close()
  await ui.start(true)
  await settle()
  assert.equal(ui.dialog.value.open,false)
  assert.equal(ui.preview.value,undefined)
  assert.equal(ui.costStep.value,false)
  assert.deepEqual(s.calls.map(c=>c[0]),['groups/preview','groups/dismiss'])
  assert.deepEqual(s.at('groups/dismiss'),[{conversationId:A,id:item.id}])
})

test('取消尚未返回的预览，迟到时撤销旧票据，不撤销新票据',async()=>{
  const first=Promise.withResolvers(),old=groupPreview(),next=groupPreview()
  const results=[first.promise,next]
  const s=groupSite((path,cmd)=>{
    if(path==='groups/preview')return results.shift()
    if(path==='groups/dismiss')return true
    if(path==='groups/respond')return {state:'committed',id:cmd.operationId}
    throw new Error(path)
  }),ui=s.reply()
  const opening=ui.open(true)
  ui.close()
  await ui.open(true)
  first.resolve(old)
  await opening
  assert.deepEqual(s.at('groups/dismiss'),[{conversationId:A,id:old.id}])
  assert.equal(ui.preview.value.id,next.id)
  await ui.start()
  assert.equal(s.at('groups/respond')[0].proof,next.proof)
  assert.equal(s.at('groups/dismiss').length,1)
})

test('漏送后处理过其他历史，重试仍绑定服务端给出的原轮次',async()=>{
  const s=groupSite(()=>groupPreview()),ui=s.reply()
  s.props.detail.round={id:turnId,state:'done',rewrite:B,retryable:false}
  s.props.detail.retry=crypto.randomUUID()
  await vue.nextTick()
  await ui.open(true)
  assert.equal(s.at('groups/preview')[0].retry,s.props.detail.retry)
  assert.equal(s.at('groups/respond').length,0)
  ui.close()
})
