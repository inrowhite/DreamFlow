import {test} from 'node:test'
import assert from 'node:assert/strict'
import {readFileSync} from 'node:fs'
import {setImmediate as next} from 'node:timers/promises'
import {compileScript,parse} from 'vue/compiler-sfc'
import * as vue from 'vue'
import ts from 'typescript'
import * as life from '../life.ts'

function compile(name){
  const source=readFileSync(new URL('../'+name+'.vue',import.meta.url),'utf8')
  const script=compileScript(parse(source).descriptor,{id:'social'}).content
  const code=ts.transpileModule(script,{compilerOptions:{module:ts.ModuleKind.CommonJS,target:ts.ScriptTarget.ES2022}}).outputText
  return new Function('require','exports',code)
}
const summary=compile('ClockSummary'),social=compile('LifeSocial'),routine=compile('LifeRoutine'),panel=compile('LifePanel')
const group=compile('GroupHistory'),personal=compile('ChatRevisions')
const id=()=>crypto.randomUUID()
const branch=id(),revision=id(),actor=id(),another=id(),room=id(),pair=id(),stamp=id()
const status={branchId:branch,revision,pending:1,automatic:false,reason:'只允许手动触发',
  usage:{simulation:{requests:1,limit:10,delivered:2,settled:0.13,pending:0,currency:'CNY'},online:null}}
const request={id:id(),speakerId:another,roomId:pair,service:'本机',model:'demo',estimate:0,online:false,notice:'仅本地',messages:[],maxLines:1}
const a={id:actor,control:'agent',profile:{mood:'',sharing:1,initiative:2,preference:'any'},slots:[]}
const state={branchId:branch,author:true,viewerId:null,stamp,actors:[a,{id:another,control:'agent'}],
  events:{items:[]},rooms:[{id:room,actors:[actor]},{id:pair,actors:[another]}],
  policies:[{roomId:room,enabled:true,quiet:false,limit:5,pace:'mixed'}]}
function mount(component,props,route=()=>undefined){
  const calls=[],events=[],connected=vue.ref(true)
  const api=async(path,body)=>{
    calls.push([path,body?JSON.parse(JSON.stringify(body)):null])
    return path==='providers'?[]:route(path,body)
  }
  const lib={},modules={vue:{...vue,onMounted(){},onBeforeUnmount(){}},'./life':life,
    './service':{api,connected},'./groupOperations':{responseChecks:new Map(),revisionChecks:new Map()}}
  component(name=>modules[name]??{},lib)
  const ui=lib.default.setup(props,{expose(){},emit:(event,body)=>events.push([event,body])})
  if(ui.dialog)ui.dialog.value={showModal(){},close(){}}
  return {ui,calls,events,connected}
}
test('无活跃分支不读取统计，账本不可核实时不伪造零用量',async()=>{
  const {ui,calls}=mount(summary,{branch:'',revision})
  await next()
  assert.equal(calls.length,0)
  assert.equal(ui.summary.value,undefined)
  assert.equal(life.validDaily(status.usage.simulation),true)
  assert.equal(life.validDaily(status.usage.online),false)
  assert.equal(life.validDaily({...status.usage.simulation,settled:null}),false)
})
test('用量与待办绑定时钟修订，A→B→A 迟到结果与失败不会留下旧统计',async()=>{
  const first=Promise.withResolvers()
  const props=vue.reactive({branch,revision})
  let response=first.promise
  const {ui,calls}=mount(summary,props,()=>response)
  props.branch=id()
  response=Promise.reject(new TypeError())
  await next()
  assert.equal(ui.failed.value,true)
  props.branch=branch
  props.revision=id()
  response={...status,revision:props.revision,pending:2}
  await next()
  first.resolve(status)
  await next()
  assert.equal(ui.summary.value.pending,2)
  for(const bad of [status,{...response,automatic:true},{...response,pending:null}]){
    response=bad
    await ui.refresh()
    assert.equal(ui.summary.value,undefined)
    assert.equal(ui.failed.value,true)
  }
  assert.ok(calls.every(([p,body])=>p==='life/status' && !body))
})
test('自动挑人只生成一次手动预览，指定人物和指定会话必须准确匹配',async()=>{
  const {ui,events}=mount(social,{actor:a,view:state,settings:false})
  assert.equal(ui.pick.value,false)
  assert.equal(ui.online.value,false)
  assert.deepEqual(ui.rooms.value.map(r=>r.id),[room])
  ui.pick.value=true
  ui.speak()
  const cmd={action:'speak',actorId:life.chooseSpeaker,roomId:null,online:false}
  assert.deepEqual(events,[['plan',cmd]])
  assert.equal(life.validSpeaker(state,cmd,request),true)
  assert.equal(life.validSpeaker(state,{...cmd,actorId:actor},request),false)
  assert.equal(life.validSpeaker(state,{...cmd,roomId:room},request),false)
  assert.equal(life.validSpeaker(state,cmd,{...request,speakerId:actor}),false)
  assert.equal(life.validSpeaker(state,cmd,{...request,speakerId:null}),false)
  const active=mount(panel,{branch},path=>path==='life/preview'?request:state)
  active.ui.identity('author')
  await next()
  await active.ui.plan(cmd)
  assert.equal(active.ui.preview.value.speakerId,another)
  await active.ui.confirm()
  assert.equal(active.calls.filter(([p])=>p==='life/confirm').length,0)
})
test('默认会话冷却、有效边界与非法值不得混用',()=>{
  const {ui,events}=mount(social,{actor:a,view:state,settings:true})
  assert.equal(ui.policy.value.cooldownMinutes,15)
  for(const n of [-1,0.5,'',1441]){ui.policy.value.cooldownMinutes=n;ui.save()}
  assert.equal(events.length,0)
  for(const n of [0,1440]){ui.policy.value.cooldownMinutes=n;ui.save()}
  assert.deepEqual(events.map(([,cmd])=>cmd.policy.cooldownMinutes),[0,1440])
  assert.ok(events.every(([,cmd])=>cmd.policy.roomId===room && cmd.policy.limit===5))
})
test('旧人物偏好补中档，零值不覆盖，未保存时段不会被移除或保存其他表单冲掉',()=>{
  const {ui,events}=mount(routine,{actor:a,story:'2031-01-01T06:00:00'})
  for(const key of ['replySpeed','tone','length','openness'])assert.equal(ui.profile.value[key],1)
  assert.equal(life.lifePreferences({...a.profile,tone:0}).tone,0)
  ui.slot.value.activity='未保存的安排'
  assert.equal(ui.dirty.value,true)
  ui.remove(room)
  ui.remove(room)
  ui.saveProfile()
  assert.equal(events.length,0)
  ui.save()
  assert.equal(events[0][1].slots[0].activity,'未保存的安排')
  ui.slot.value.activity=''
  ui.profile.value.openness=0
  ui.save()
  ui.saveProfile()
  assert.equal(events.length,2)
  assert.equal(events[1][1].profile.openness,0)
})
test('离开前确认放弃未保存的设置，Esc 回到原页',async()=>{
  const {ui}=mount(panel,{branch},()=>state)
  ui.dialog.value.querySelector=()=>undefined
  ui.identity('author')
  await next()
  ui.switchTab('schedule')
  ui.editor.value={dirty:true}
  ui.switchTab('social')
  assert.equal(ui.tab.value,'schedule')
  ui.cancel()
  assert.equal(ui.tab.value,'schedule')
  assert.equal(ui.abandon.value,undefined)
  ui.switchTab('social')
  ui.discard()
  assert.equal(ui.tab.value,'social')
})
test('私聊和群聊生活消息禁止重生成，仍可预览停用影响，手动消息不受影响',async()=>{
  for(const component of [group,personal]){
    const line={life:true,id:id(),label:'人物',version:1,mine:false,mode:'demo'}
    const row={trigger:id(),editions:[{version:1,current:true,text:'内容'}]}
    const {ui,calls,events}=mount(component,{room:{id:room,last:1,history:1},lines:[line]},
      path=>path.endsWith('/impact')?{confirmation:'待核对'}:row)
    await ui.open(line)
    ui.generate()
    assert.equal(events.length,0)
    await ui.revise()
    assert.equal(ui.impact.value.confirmation,'待核对')
    assert.equal(calls.at(-1)[1].target.messageId,line.id)
    await ui.open({...line,life:false})
    ui.generate()
    assert.equal(events[0][0],'generate')
  }
})

async function pendingSpeech(){
  const sent=Promise.withResolvers(),stopped=Promise.withResolvers()
  const site=mount(panel,{branch},path=>path==='life/preview'?request:
    path==='life/confirm'?sent.promise:path==='life/stop'?stopped.promise:state)
  site.ui.identity('author')
  await next()
  await site.ui.plan({action:'speak',actorId:life.chooseSpeaker,roomId:null,online:false})
  return {...site,sent,stopped,stops:()=>site.calls.filter(([p])=>p==='life/stop')}
}
test('预览和未批准请求不能停止，插话必须等准确的原轮次停止成功，再打开程序选中的原会话',async()=>{
  const {ui,stops,events,sent,stopped}=await pendingSpeech()
  await ui.stopRound(true)
  await ui.confirm()
  await ui.stopRound()
  assert.equal(stops().length,0)
  ui.approve.value=true
  const sending=ui.confirm()
  assert.equal(ui.sending.value.roomId,pair)
  const interrupt=ui.stopRound(true)
  await ui.stopRound(true)
  await ui.stopRound()
  assert.deepEqual(stops(),[['life/stop',{id:request.id,branchId:branch}]])
  sent.resolve({notice:'迟到的确认'})
  await sending
  assert.equal(ui.busy.value,true)
  assert.equal(ui.stopping.value,true)
  assert.deepEqual(events,[])
  stopped.resolve({notice:'已停止'})
  await interrupt
  assert.deepEqual(events,[['close',undefined],['room',pair]])
})
test('只停止本轮保留面板，后到的确认失败不覆盖停止结果',async()=>{
  const {ui,events,sent,stopped,stops}=await pendingSpeech()
  ui.approve.value=true
  const sending=ui.confirm()
  const stop=ui.stopRound()
  stopped.resolve({notice:'已停止，已送达内容保留。'})
  await stop
  sent.reject(new TypeError())
  await sending
  assert.equal(ui.ready.value,true)
  assert.equal(ui.sending.value,undefined)
  assert.equal(ui.error.value,'')
  assert.match(ui.notice.value,/已停止/)
  assert.equal(stops().length,1)
  assert.deepEqual(events,[])
})
test('停止回包丢失或断线时不跳转、不报成功、不自动重试',async()=>{
  for(const disconnect of [false,true]){
    const {ui,events,connected,calls,sent,stopped,stops}=await pendingSpeech()
    ui.approve.value=true
    const sending=ui.confirm()
    const interrupt=ui.stopRound(true)
    if(disconnect){
      connected.value=false
      await next()
      connected.value=true
      await next()
      stopped.resolve({notice:'迟到的停止成功'})
    }else stopped.reject(new TypeError())
    await interrupt
    sent.resolve({notice:'迟到的确认成功'})
    await sending
    await ui.stopRound(true)
    assert.equal(ui.ready.value,false)
    assert.match(ui.error.value,/未知|尚未确认/)
    assert.equal(ui.notice.value,'')
    await ui.load(false,true)
    assert.equal(ui.ready.value,true)
    assert.equal(stops().length,1)
    assert.equal(calls.filter(([p])=>p==='life/confirm').length,1)
    assert.deepEqual(events,[])
  }
})

const activeRound=(n=0)=>({id:request.id,branchId:branch,roomId:pair,actorId:another,background:false,canStop:true,
  state:n?'delivering':'running',delivered:n,notice:'未送达的内容不会进入历史。',pending:false})
function roundSite(){
  let rounds=[]
  const sent=Promise.withResolvers(),stopped=Promise.withResolvers()
  const site=mount(panel,{branch},path=>path==='life/preview'?request:
    path==='life/confirm'?sent.promise:path==='life/stop'?stopped.promise:{...state,rounds})
  return {...site,sent,stopped,replace:items=>rounds=items,stops:()=>site.calls.filter(([p])=>p==='life/stop')}
}
test('首条前、首条后、末条前断连后，只停止重新授权的原操作，不重发确认',async()=>{
  for(const count of [0,1,2]){
    const {ui,connected,sent,stopped,replace,stops,calls}=roundSite()
    ui.identity('author')
    await next()
    await ui.plan({action:'speak',actorId:another,roomId:pair,online:false})
    ui.approve.value=true
    const sending=ui.confirm()
    connected.value=false
    await next()
    const other={...activeRound(),id:id(),actorId:actor,roomId:room}
    replace([other,activeRound(count)])
    connected.value=true
    await next()
    await ui.load(false,true)
    assert.equal(ui.ready.value,true)
    const stopping=ui.stopRound(false,request.id)
    assert.deepEqual(stops(),[['life/stop',{id:request.id,branchId:branch}]])
    await ui.stopRound(false,request.id)
    assert.equal(stops().length,1)
    replace([other,{...activeRound(count),state:'cancelled',canStop:false}])
    stopped.resolve({notice:'已停止本轮。'})
    await stopping
    sent.resolve({notice:'旧确认迟到'})
    await sending
    assert.equal(ui.notice.value,'已停止本轮。')
    assert.equal(ui.rounds.value.find(r=>r.id===request.id).delivered,count)
    assert.equal(ui.rounds.value.find(r=>r.id===other.id).canStop,true)
    await ui.stopRound(false,request.id)
    assert.equal(stops().length,1)
    assert.equal(calls.filter(([p])=>p==='life/confirm').length,1)
  }
})
test('旧预览没有结构化条数或超出单人限制时拒绝批准，实际余量二可预览两条',async()=>{
  for(const maxLines of [undefined,null,0,-1,1.5,2,3,4]){
    const cmd={action:'speak',actorId:another,roomId:pair,online:false}
    const site=mount(panel,{branch},path=>path==='life/preview'?{...request,maxLines}:state)
    site.ui.identity('author')
    await next()
    await site.ui.plan(cmd)
    assert.equal(site.ui.preview.value,undefined)
    assert.equal(site.calls.some(([p])=>p==='life/confirm'),false)
  }
  const members={...state,actors:[{id:another,profile:{sharing:2}}],rooms:[{id:pair,group:true,actors:[another]}]}
  const site=mount(panel,{branch},p=>p==='life/preview'?{...request,maxLines:2}:members)
  site.ui.identity('author')
  await next()
  await site.ui.plan({action:'speak',actorId:another,roomId:pair,online:false})
  assert.equal(site.ui.preview.value.maxLines,2)
})
test('确认超时只读取服务端状态，授权轮次重新可停，无第二笔提交',async()=>{
  const {ui,sent,stopped,replace,calls,stops}=roundSite()
  ui.identity('author')
  await next()
  await ui.plan({action:'speak',actorId:another,roomId:pair,online:false})
  ui.approve.value=true
  const confirming=ui.confirm()
  replace([activeRound(1)])
  sent.reject(new DOMException('timeout','TimeoutError'))
  await confirming
  await next()
  assert.equal(ui.ready.value,true)
  assert.equal(ui.rounds.value[0].canStop,true)
  assert.equal(ui.preview.value,undefined)
  await ui.confirm()
  await ui.stopRound()
  assert.equal(stops().length,0)
  const stop=ui.stopRound(false,request.id)
  replace([])
  stopped.resolve({notice:'本轮已停止，已送达 1 条。'})
  await stop
  assert.equal(calls.filter(([p])=>p==='life/confirm').length,1)
  assert.equal(stops().length,1)
})
test('重新打开按服务端多轮逐个控制，撤权与旧分支命令不会套用最新一轮',async()=>{
  const {ui,replace,stopped,stops,events}=roundSite()
  const old=activeRound(1),fresh={...activeRound(0),id:id(),actorId:actor,roomId:room,background:true}
  replace([old,fresh])
  ui.identity('author')
  await next()
  assert.equal(ui.rounds.value.length,2)
  replace([fresh])
  await ui.load(true)
  await ui.stopRound(true,old.id)
  await ui.stopRound(true)
  assert.equal(stops().length,0)
  const stop=ui.stopRound(true,fresh.id)
  assert.deepEqual(stops(),[['life/stop',{id:fresh.id,branchId:branch}]])
  stopped.resolve({notice:'已停止。'})
  await stop
  assert.deepEqual(events,[['close',undefined],['room',room]])
})
test('无权的身份、同名其他房间、重复编号、终态与借用旧代次均不给停止权',async()=>{
  const row=activeRound(1)
  for(const view of [
    {...state,author:false,rounds:[row]}, {...state,rounds:[row,row]},
    {...state,rounds:[{...row,branchId:id()}]}, {...state,rounds:[{...row,roomId:room}]},
    {...state,actors:[{id:another,control:'user'}],rounds:[row]},
    {...state,paused:true,rounds:[row]}, {...state,rounds:[{...row,canStop:false}]},
    ...['done','failed','stale','cancelled'].map(s=>({...state,rounds:[{...row,state:s}]}))
  ])assert.equal(life.visibleRounds(view).some(r=>r.canStop),false)
  const {ui,replace,stops}=roundSite()
  replace([row])
  ui.identity('author')
  await next()
  replace([])
  await ui.load(true)
  await ui.stopRound(false,row.id)
  assert.equal(stops().length,0)
})
test('确认迟到不清掉重连后另起的新轮，明确停止新轮不会误用旧编号',async()=>{
  const old=Promise.withResolvers(),fresh=Promise.withResolvers(),cmd={action:'speak',actorId:another,roomId:pair,online:false}
  const key=id(),done={...activeRound(2),state:'done',canStop:false}
  let received=false
  const {ui,calls,connected}=mount(panel,{branch},(path,body)=>{
    if(path==='life/preview')return received?{...request,id:key}:request
    if(path==='life/confirm')return body.id===key?fresh.promise:old.promise
    if(path==='life/stop')return {notice:'已停止新轮。'}
    return {...state,rounds:received?[done]:[]}
  })
  ui.identity('author')
  await next()
  await ui.plan(cmd)
  ui.approve.value=true
  const first=ui.confirm()
  connected.value=false
  await next()
  received=true
  connected.value=true
  await next()
  assert.equal(ui.rounds.value[0].canStop,false)
  await ui.plan(cmd)
  ui.approve.value=true
  const second=ui.confirm()
  old.resolve({notice:'过时回包',round:done})
  await first
  assert.equal(ui.sending.value.id,key)
  await ui.stopRound()
  fresh.resolve({notice:'迟到的新轮结果'})
  await second
  assert.equal(ui.notice.value,'已停止新轮。')
  assert.deepEqual(calls.filter(([p])=>p==='life/stop'),[['life/stop',{id:key,branchId:branch}]])
})
test('首次投递、静默、部分送达、整轮完成和计量待核均保留后端原判定',async()=>{
  const rows=[
    ['ready',0,'排队中'],['delivering',1,'分批送达中'],['done',0,'保持沉默'],['done',2,'全部送达'],
    ['stale',1,'部分送达'],['failed',0,'未送达'],['cancelled',1,'已停止 · 部分送达']
  ]
  for(const [phase,delivered,title] of rows){
    const row={...activeRound(delivered),state:phase,pending:true,notice:'指定结果，计量待核。'}
    const result=life.visibleRounds({...state,rounds:[row]})[0]
    assert.equal(life.roundState(result),title)
    assert.equal(result.pending,true)
    assert.equal(result.delivered,delivered)
    assert.equal(result.notice,row.notice)
  }
})
test('队列摘要不以静态零代替缺失或非法数字',async()=>{
  const active={waiting:2,running:1,skipped:3,next:'2031-08-18T09:00:00'}
  let queue=active
  const {ui}=mount(summary,{branch,revision},()=>({...status,queue}))
  await next()
  assert.deepEqual(ui.queue.value,active)
  for(const invalid of [undefined,{...active,waiting:null},{...active,running:-1},{...active,skipped:0.5}]){
    queue=invalid
    await ui.refresh()
    assert.equal(ui.queue.value,undefined)
    assert.equal(ui.summary.value.pending,1)
  }
})
