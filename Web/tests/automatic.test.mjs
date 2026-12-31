import {test} from 'node:test'
import assert from 'node:assert/strict'
import {readFileSync} from 'node:fs'
import {setImmediate as next} from 'node:timers/promises'
import {compileScript,compileTemplate,parse} from 'vue/compiler-sfc'
import * as server from 'vue/server-renderer'
import * as vue from 'vue'
import ts from 'typescript'
import * as life from '../life.ts'

const id=()=>crypto.randomUUID()
const branch=id(),revision=id(),room=id(),pair=id(),actor=id()
function view(){
  return {branchId:branch,world:'合成世界',branch:'生活',author:true,viewerId:null,stamp:id(),paused:false,
    actors:[{id:actor,control:'agent'}],events:{items:[]},
    rooms:[{id:room,label:'山海',group:true,actors:[actor]},{id:pair,label:'明月',group:false,actors:[actor]}],
    policies:[room,pair].map(roomId=>({roomId,enabled:true,quiet:false,limit:5,pace:'mixed'}))}
}
function mount(name,props,route){
  const source=readFileSync(new URL('../'+name+'.vue',import.meta.url),'utf8')
  const script=compileScript(parse(source).descriptor,{id:'automatic'}).content
  const code=ts.transpileModule(script,{compilerOptions:{module:ts.ModuleKind.CommonJS,target:ts.ScriptTarget.ES2022}}).outputText
  const calls=[],events=[],connected=vue.ref(true),lib={},dispose=[]
  const api=async(path,body)=>{
    calls.push([path,body?structuredClone(body):null])
    return path==='providers'?[]:route(path,body)
  }
  const modules={vue:{...vue,onMounted(){},onBeforeUnmount(fn){dispose.push(fn)}},
    './life':life,'./service':{api,connected}}
  new Function('require','exports',code)(key=>modules[key]??{},lib)
  const ui=lib.default.setup(props,{expose(){},emit:(event,arg)=>events.push([event,arg])})
  return {ui,calls,events,connected,dispose}
}

test('普通生活分支允许作者从界面管理自动互动，本人查看与单次试发均不代表授权',async()=>{
  const {ui,calls}=mount('LifePanel',{branch},()=>view())
  assert.ok(!ui.available.value.includes('automatic'))
  ui.identity('author')
  await next()
  assert.ok(ui.available.value.includes('automatic'),'作者看不到自动互动入口')
  ui.switchTab('automatic')
  assert.equal(ui.tab.value,'automatic')
  assert.equal(calls.some(([path])=>path==='life/automatic'),false)
})

const epoch=id()
function snapshot(state='off',overrides={}){
  const granted=state==='running'||state==='paused'
  return {branchId:branch,revision,pending:1,reason:'合成状态',automatic:state==='running'||state==='pending'||state==='limited',
    usage:{simulation:{requests:0,limit:10,delivered:0,pending:0,settled:0,currency:'CNY'},online:null},
    control:{version:id(),rooms:granted?[room]:[],state,intervalSeconds:300,canStart:state!=='running',
      daily:3,monthly:10,dayHeld:0,monthHeld:0,daySpent:0,monthSpent:0,next:null,last:null,
      generation:granted?epoch:null,...overrides}}
}
function harness(initial=snapshot()){
  const current={value:initial}
  const route=(path,body)=>{
    if(path==='life/automatic'){
      if(current.post)return current.post(body)
      current.value=snapshot(({start:'running',pause:'paused',resume:'running',revoke:'off'})[body.action])
    }else if(path!=='life/status')throw Error('unexpected API')
    return current.value
  }
  const props=vue.reactive({view:view(),enabled:true})
  const setup=mount('LifeAutomatic',props,route)
  return {...setup,current,props,writes:()=>setup.calls.filter(([,body])=>body).map(([,body])=>body)}
}
test('手动选择会话和频率，每次变更清除勾选，仅一次本地授权，不允许任意模型',async()=>{
  const {ui,writes,current,calls}=harness()
  const {version}=current.value.control
  await next()
  assert.deepEqual(calls,[['life/status',null]])
  assert.deepEqual(ui.rooms.value,[])
  assert.equal(ui.seconds.value,300)
  assert.equal(ui.confirmed.value,false)
  await ui.change('start')
  ui.rooms.value=[room]
  ui.confirmed.value=true
  ui.rooms.value.push(pair)
  assert.equal(ui.confirmed.value,false)
  ui.confirmed.value=true
  ui.seconds.value=30
  assert.equal(ui.confirmed.value,false)
  await ui.change('start')
  assert.equal(writes().length,0)
  ui.confirmed.value=true
  await Promise.all([ui.change('start'),ui.change('start')])
  assert.deepEqual(writes(),[{branchId:branch,action:'start',version,rooms:[room,pair],model:'local',intervalSeconds:30,confirmed:true}])
  assert.equal(ui.status.value.state,'running')
  assert.equal(ui.confirmed.value,false)
  assert.ok(calls.every(([path])=>path==='life/status'||path==='life/automatic'))
})
test('暂停和撤销只针对当前版本，恢复必须另行同意，不重复使用启动参数',async()=>{
  const {ui,writes,current}=harness(snapshot('running'))
  await next()
  const start=current.value.control.version
  await ui.change('pause')
  assert.equal(ui.status.value.state,'paused')
  const pause=current.value.control.version
  await ui.change('resume')
  await ui.change('pause')
  assert.equal(writes().length,1)
  ui.confirmed.value=true
  await ui.change('resume')
  const resume=current.value.control.version
  await ui.change('revoke')
  await ui.change('revoke')
  assert.deepEqual(writes(),[{action:'pause',branchId:branch,version:start},
    {action:'resume',branchId:branch,version:pause,confirmed:true},{action:'revoke',branchId:branch,version:resume}])
  assert.equal(ui.status.value.state,'off')
  assert.deepEqual(ui.rooms.value,[])
})
test('会话停用、免打扰、上限为零、失去会话及间隔越界均阻止授权',async()=>{
  const {ui,props,writes}=harness()
  await next()
  for(const policy of [{enabled:false},{quiet:true},{limit:0}]){
    const nextView=view()
    Object.assign(nextView.policies[0],policy)
    props.view=nextView
    await next()
    ui.rooms.value=[room]
    ui.confirmed.value=true
    await ui.change('start')
    assert.equal(ui.permitted.value,false)
  }
  props.view=view()
  await next()
  for(const invalid of [[room,room],[id()],[]]){
    ui.rooms.value=invalid
    ui.confirmed.value=true
    await ui.change('start')
  }
  ui.rooms.value=[room]
  for(const n of [0,-1,29,31,3601,60.5,'300']){
    ui.seconds.value=n
    ui.confirmed.value=true
    await ui.change('start')
  }
  assert.deepEqual(writes(),[])
  for(const n of [30,60,300,900,1800,3600]){
    ui.seconds.value=n
    assert.equal(ui.permitted.value,true)
  }
})
test('到达次数或日月硬限额、预留占满、计量待核时不授权，不自动切换渠道',async()=>{
  const {ui,writes,current}=harness()
  await next()
  for(const [budget,daily] of [[{daily:0},{}],[{monthHeld:7,monthSpent:3},{}],[{daySpent:1,dayHeld:2},{}],
    [{},{requests:10}],[{},{limit:0}],[{},{pending:1}],[{},{settled:null}],[{canStart:false},{}]]){
    current.value=snapshot('off',budget)
    Object.assign(current.value.usage.simulation,daily)
    await ui.refresh()
    ui.rooms.value=[room]
    ui.confirmed.value=true
    await ui.change('start')
    assert.equal(ui.permitted.value,false)
  }
  assert.deepEqual(writes(),[])
})
test('达限和待核时仅允许暂停或撤销已有授权，未授权时不伪造运行代次',async()=>{
  for(const state of ['limited','pending']){
    for(const action of ['pause','revoke']){
      const {ui,writes,current}=harness(snapshot(state,{generation:epoch,rooms:[room],canStart:false}))
      const {version}=current.value.control
      await next()
      await ui.change(action)
      assert.deepEqual(writes(),[{branchId:branch,action,version}])
      current.value=snapshot(state,{canStart:false})
      await ui.refresh()
      await ui.change(action)
      assert.equal(writes().length,1)
    }
  }
})
test('断线后只读核对，旧确认迟到不会覆盖重连读取的已失效状态',async()=>{
  const {ui,current,writes,connected,events}=harness()
  await next()
  const pending=Promise.withResolvers()
  current.post=()=>pending.promise
  ui.rooms.value=[room]
  ui.confirmed.value=true
  const running=ui.change('start')
  connected.value=false
  assert.equal(ui.snapshot.value,undefined)
  assert.equal(ui.confirmed.value,false)
  assert.match(ui.problem.value,/不会自动重发/)
  current.value=snapshot('invalid',{last:'已停止'})
  connected.value=true
  await next()
  pending.resolve(snapshot('running'))
  await running
  assert.equal(ui.status.value.state,'invalid')
  assert.deepEqual(ui.rooms.value,[])
  assert.deepEqual(events,[['busy',true],['busy',false]])
  assert.equal(writes().length,1)
})
test('撤销回包丢失后不声称成功，仅重新读取当前授权和代次',async()=>{
  const {ui,current,writes}=harness(snapshot('running'))
  await next()
  current.post=()=>{current.value=snapshot('off');throw new TypeError('offline')}
  await ui.change('revoke')
  assert.match(ui.problem.value,/尚未确认/)
  assert.equal(ui.status.value.state,'off')
  assert.equal(writes().length,1)
})
test('无作者、时钟暂停、未授权版本、跨分支及读取错误时拒绝写操作',async()=>{
  const {ui,current,props,writes}=harness()
  await next()
  ui.rooms.value=[room]
  ui.confirmed.value=true
  props.view.paused=true
  await ui.change('start')
  props.view.paused=false
  props.view.author=false
  assert.equal(ui.snapshot.value,undefined)
  await ui.change('start')
  props.view.author=true
  await next()
  for(const bad of [undefined,{...snapshot(),control:undefined},{...snapshot(),branchId:id()},snapshot('paused',{generation:null}),
    snapshot('running',{rooms:[room,room]}),snapshot('unknown'),snapshot('off',{daily:null}),snapshot('off',{version:''})]){
    current.value=bad
    await ui.refresh()
    assert.equal(ui.failed.value,true)
    assert.equal(ui.snapshot.value,undefined)
    ui.rooms.value=[room]
    ui.confirmed.value=true
    await ui.change('start')
  }
  assert.deepEqual(writes(),[])
})
test('时钟状态面板真实显示运行状态，旧读取和旧批准不得跨版本复用',async()=>{
  const {ui,current,writes}=harness()
  const clock=mount('ClockSummary',{branch,revision},()=>snapshot('running'))
  await next()
  assert.equal(clock.ui.summary.value.control.state,'running')
  ui.rooms.value=[room]
  ui.confirmed.value=true
  const early=Promise.withResolvers()
  current.value=early.promise
  const late=ui.refresh()
  current.value=snapshot()
  await ui.refresh()
  early.resolve(snapshot('running'))
  await late
  assert.equal(ui.status.value.version,current.value.control.version)
  assert.equal(ui.confirmed.value,false)
  assert.deepEqual(ui.rooms.value,[])
  await ui.change('start')
  assert.deepEqual(writes(),[])
})

function renderAutomatic({ui,props}){
  const filename='LifeAutomatic.vue'
  const source=readFileSync(new URL('../'+filename,import.meta.url),'utf8')
  const {descriptor}=parse(source)
  const bindings=compileScript(descriptor,{id:'automatic'}).bindings
  const result=compileTemplate({filename,id:'automatic',source:descriptor.template.content,
    ssr:true,ssrCssVars:[],compilerOptions:{bindingMetadata:bindings}})
  assert.deepEqual(result.errors,[])
  const code=ts.transpileModule(result.code,{compilerOptions:{module:ts.ModuleKind.CommonJS,target:ts.ScriptTarget.ES2022}}).outputText
  const lib={},output=[]
  new Function('require','exports',code)(key=>key==='vue'?vue:server,lib)
  lib.ssrRender({},text=>output.push(text),null,{},props,vue.proxyRefs(ui))
  return output.join('')
}
test('本地授权模板给出会话名、间隔与确认框，运行和暂停均可核对完整授权编号',async()=>{
  const panel=harness()
  await next()
  const html=renderAutomatic(panel)
  assert.match(html,/data-state="off"/)
  assert.match(html,/type="checkbox"[^>]+aria-label="山海"/)
  assert.match(html,/aria-label="检查间隔"/)
  assert.match(html,/我同意本次本地模拟/)
  assert.match(html,/data-auto="start" disabled/)
  assert.doesNotMatch(html,/data-auto="generation"|data-auto="resume"| checked/)
  for(const state of ['running','paused']){
    panel.current.value=snapshot(state)
    await panel.ui.refresh()
    const granted=renderAutomatic(panel)
    assert.ok(granted.includes('aria-label="本次授权 '+epoch+'"'))
    assert.ok(granted.includes('本次授权 '+epoch+'</p>'))
    assert.match(granted,/撤销授权/)
    assert.doesNotMatch(granted,/data-auto="room"|data-auto="start"| checked/)
    if(state==='paused')assert.match(granted,/data-auto="resume" disabled/)
    else assert.match(granted,/暂停自动互动/)
  }
})
test('同名房间显示编号区分，授权上限 64 个，在新授权前不能增加第 65 个',async()=>{
  const {props,ui,writes}=harness()
  props.view={...view(),rooms:[],policies:[]}
  const list=Array.from({length:65},()=>id())
  for(const roomId of list){
    props.view.rooms.push({id:roomId,label:'同名会话',group:true,actors:[actor]})
    props.view.policies.push({roomId,enabled:true,quiet:false,limit:5})
  }
  await next()
  ui.rooms.value=list.slice(0,64)
  assert.equal(ui.permitted.value,true)
  const html=renderAutomatic({props,ui})
  assert.ok(html.includes('aria-label="同名会话 · '+list[64].slice(0,8)+'"'))
  ui.rooms.value=list
  ui.confirmed.value=true
  assert.equal(ui.permitted.value,false)
  await ui.change('start')
  assert.deepEqual(writes(),[])
})
test('已暂停的授权即使用量变化未更换操作版本，也必须重新核对后再恢复',async()=>{
  const {ui,current,writes}=harness(snapshot('paused'))
  await next()
  ui.confirmed.value=true
  const updated=structuredClone(current.value)
  updated.usage.simulation.requests++
  current.value=updated
  await ui.refresh()
  assert.equal(ui.confirmed.value,false)
  await ui.change('resume')
  assert.deepEqual(writes(),[])
})
test('人物保存后回读完成前不提前提示成功，切自动互动不会把已提交内容误报为未保存',async()=>{
  const before=view(),after=view(),read=Promise.withResolvers()
  let saved=false
  const {ui,calls}=mount('LifePanel',{branch},path=>{
    if(path==='life/edit'){saved=true;return {notice:'已保存人物状态'}}
    return saved?read.promise:before
  })
  ui.identity('author')
  await next()
  ui.switchTab('schedule')
  ui.editor.value={dirty:true,fields:{近期关注:'合成巡查'}}
  const writing=ui.edit({action:'profile',actorId:actor,profile:{focus:'合成巡查'}})
  await next()
  assert.equal(ui.loading.value,true)
  ui.switchTab('automatic')
  assert.equal(ui.abandon.value,undefined,'已保存后的旧编辑器不应触发放弃确认')
  assert.equal(ui.tab.value,'schedule')
  assert.equal(ui.notice.value,'')
  read.resolve(after)
  await writing
  assert.equal(ui.view.value.stamp,after.stamp)
  assert.match(ui.notice.value,/已保存/)
  ui.editor.value={dirty:false}
  ui.switchTab('automatic')
  assert.equal(ui.tab.value,'automatic')
  assert.equal(calls.filter(([path])=>path==='life/edit').length,1)
  ui.switchTab('schedule')
  ui.editor.value={dirty:true,fields:{近期关注:'另一笔新编辑'}}
  ui.switchTab('automatic')
  assert.equal(ui.tab.value,'schedule')
  assert.ok(ui.abandon.value)
})
