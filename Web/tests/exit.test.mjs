import {test} from 'node:test'
import assert from 'node:assert/strict'
import {readFileSync} from 'node:fs'
import {setImmediate as turn} from 'node:timers/promises'
import {compileScript,parse} from 'vue/compiler-sfc'
import * as vue from 'vue'
import * as pinia from 'pinia'
import * as layout from '../layout.ts'
import * as context from '../context.ts'
import * as life from '../life.ts'
import ts from 'typescript'

function compile(file){
  const src=readFileSync(new URL('../'+file,import.meta.url),'utf8')
  const script=file.endsWith('.vue')?compileScript(parse(src).descriptor,{id:'exit'}).content:src
  return new Function('require','exports',ts.transpileModule(script,{compilerOptions:{
    module:ts.ModuleKind.CommonJS,target:ts.ScriptTarget.ES2022}}).outputText)
}
const workspace=compile('workspace.ts'),panel=compile('LifePanel.vue'),routine=compile('LifeRoutine.vue')
const social=compile('LifeSocial.vue'),events=compile('LifeEvents.vue'),clock=compile('ClockPanel.vue')
const id=()=>crypto.randomUUID()

async function start(){
  const writes=[],bridge=[],actor={id:id(),name:'合成人物',profile:{focus:''},slots:[]}
  const branch=id(),room=id(),userId=id(),stamp=id(),item={id:id(),revision:id(),allowed:['act'],people:[userId,actor.id]}
  const view={branchId:branch,userId,stamp,viewerId:null,author:true,actors:[actor],events:{items:[item]},
    rooms:[{id:room,actors:[actor.id]}],policies:[{roomId:room,enabled:true,quiet:false,limit:12,pace:'mixed'}]}
  const choice={id:branch,worldId:id(),worldRevision:id(),branchRevision:id(),label:'',story:null,mode:'real',offline:'advance'}
  globalThis.window={chrome:{webview:{postMessage:s=>bridge.push(s)}},setTimeout,clearTimeout,setInterval:()=>1,clearInterval(){}}
  globalThis.document={querySelector:()=>null,activeElement:{isConnected:true,focus(){}}}
  pinia.setActivePinia(pinia.createPinia())
  const service={changes:{on(){}},connected:vue.ref(true),problem:vue.ref(''),connect:async()=>{},
    api:async(path,body)=>{
      if(body)writes.push({path,body})
      if(path==='workspace')return {state:null,revision:0}
      if(path==='clock')return {choices:[choice],activeId:null,revision:stamp}
      if(path.startsWith('life/'))return body?{notice:'已保存'}:view
      return []
    }}
  const modules={vue:{...vue,onBeforeUnmount(){},onMounted(){}},pinia,'./service':service,
    './life':life,'./layout':layout,'./context':context}
  function load(fn){const lib={};fn(name=>modules[name]??{},lib);return lib}
  function mount(fn,props){
    const exposed={}
    const ui=load(fn).default.setup(props,{emit(){},expose:x=>Object.assign(exposed,x)})
    if(ui.dialog)ui.dialog.value={showModal(){},close(){},querySelector(){}}
    return {ui,exposed:vue.proxyRefs(exposed)}
  }
  const wk=load(workspace).workspace()
  await turn()
  assert.equal(wk.loaded.value,true)
  const {ui}=mount(panel,{branch})
  ui.identity('author')
  await turn()
  const open=(tab,fn,props={})=>{
    ui.switchTab(tab)
    const child=mount(fn,{actor,view,viewer:'author',models:[],...props})
    ui.editor.value=child.exposed
    return child.ui
  }
  async function flush(){
    window.saveWorkspace()
    await turn()
    return window.saveResult
  }
  const history=()=>bridge.filter(s=>typeof s==='string'&&s.startsWith('edit:')).map(s=>JSON.parse(s.slice(5)))
  return {ui,branch,room,actor,view,item,writes,history,mount,open,flush}
}

test('未保存近期关注，面板与宿主一致识别，负对照聊天失败仍报错',async()=>{
  const {ui,open,flush,history,writes,branch,actor}=await start()
  const page=open('schedule',routine)
  assert.equal(await flush(),'ok')
  page.profile.value.focus='旧值'
  page.profile.value.focus='退出前的最后输入'
  ui.cancel()
  assert.ok(ui.abandon.value)
  ui.cancel()
  assert.equal(await flush(),'draft')
  const current=history().at(-1)
  assert.equal(current.copy.fields.近期关注,'退出前的最后输入')
  assert.equal(current.copy.branch,branch)
  assert.equal(current.copy.actor,actor.id)
  assert.equal(current.copy.viewer,'author')
  assert.ok(history().every(entry=>entry.id===current.id))
  window.flushChat=async()=>false
  assert.equal(await flush(),'error')
  window.flushChat=async()=>true
  assert.equal(writes.length,0)
  ui.cancel()
  ui.discard()
  assert.equal(history().at(-1).copy,null)
  assert.equal(await flush(),'ok')
})

test('作息、人物和模型选择不自动采纳，明确写入成功清除当前快照',async()=>{
  const {ui,open,flush,history,writes,actor}=await start()
  const page=open('schedule',routine)
  page.slot.value.activity='夜间巡桥'
  page.slot.value.place='河口'
  assert.equal(await flush(),'draft')
  assert.equal(history().at(-1).copy.fields.地点,'河口')
  page.slot.value={...page.initial}
  assert.equal(await flush(),'ok')
  page.profile.value.model={provider:id(),model:'合成模型',secret:'不应写入'}
  assert.equal(await flush(),'draft')
  const snapshot=history().at(-1).copy
  assert.match(snapshot.fields.专属模型,/合成模型/)
  assert.ok(!JSON.stringify(snapshot).includes('不应写入'))
  assert.equal(writes.length,0)
  await ui.edit({action:'profile',actorId:actor.id,profile:{focus:'手动保存'}})
  assert.equal(await flush(),'ok')
  assert.deepEqual(writes.map(x=>x.path),['life/edit'])
})

test('活动、事件操作和会话偏好保留输入，副本中没有恢复批准的字段',async()=>{
  const {open,flush,item,history,writes}=await start()
  const page=open('activity',events,{activity:true})
  page.story.value='2040-05-03T18:00'
  page.text.value='未决定的约定'
  assert.equal(await flush(),'draft')
  assert.equal(history().at(-1).copy.fields.内容,'未决定的约定')
  page.story.value=page.text.value=''
  page.review(item,'act')
  page.value.value='本人的私密行动'
  assert.equal(history().at(-1).copy.fields.输入,'本人的私密行动')
  page.selected.value=''
  assert.equal(await flush(),'ok')
  const settings=open('settings',social,{settings:true})
  settings.policy.value.limit=17
  assert.equal(history().at(-1).copy.fields.每日上限,'17')
  settings.setRoom(settings.policy.value.roomId)
  settings.director.value={provider:id(),model:'本地导演'}
  assert.match(history().at(-1).copy.fields.世界导演,/本地导演/)
  assert.equal(await flush(),'draft')
  assert.ok(!/approve|confirmCost|credential|operationId/.test(JSON.stringify(history())))
  assert.equal(writes.length,0)
})

test('时钟切换或退出保留输入，选择放弃才清理，不恢复设置批准',async()=>{
  const {mount,branch,flush,history,writes}=await start()
  const {ui}=mount(clock,{catalog:[]})
  ui.open(branch)
  await turn()
  ui.label.value='晨光'
  ui.story.value='2040-04-04T05:00'
  ui.offline.value='freeze'
  ui.mode.value='frozen'
  ui.review('select')
  assert.equal(await flush(),'draft')
  assert.equal(history().at(-1).copy.fields.离线策略,'冻结')
  ui.cancel()
  ui.cancel()
  assert.ok(ui.abandon.value)
  ui.cancel()
  assert.equal(await flush(),'draft')
  ui.cancel()
  ui.discard()
  assert.equal(await flush(),'ok')
  assert.equal(writes.length,0)
})

test('迟到保存不能把下一次聊天失败覆盖为成功',async()=>{
  const {flush}=await start()
  const late=Promise.withResolvers()
  window.flushCreation=()=>late.promise
  window.saveWorkspace()
  window.flushCreation=async()=>false
  assert.equal(await flush(),'error')
  late.resolve(true)
  await turn()
  assert.equal(window.saveResult,'error')
})
