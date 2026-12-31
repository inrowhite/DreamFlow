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
  const script=compileScript(parse(source).descriptor,{id:'life-tests'}).content
  const code=ts.transpileModule(script,{compilerOptions:{module:ts.ModuleKind.CommonJS,target:ts.ScriptTarget.ES2022}}).outputText
  return new Function('require','exports',code)
}
const panel=compile('LifePanel'),events=compile('LifeEvents')
const id=()=>crypto.randomUUID()
const branch=id(),me=id(),actor=id(),token=id()
function state(viewer='me',stamp=token){
  const author=viewer==='author'
  const person={id:actor,name:'河岸'}
  return {branchId:branch,author,userId:me,viewerId:author?null:viewer==='me'?me:viewer,events:{items:[]},stamp,
    actors:[author?{...person,slots:[{id:id(),kind:'date'}],profile:{focus:'只给作者'}}:person]}
}
async function site(route){
  const calls=[],connected=vue.ref(true),listeners={}
  const api=async(path,body)=>{
    calls.push([path,body&&structuredClone(body)])
    if(path==='providers')return []
    const result=route?.(path,body)
    if(result!==undefined)return result
    if(path.startsWith('life/'+branch+'?viewer='))return state(path.split('=')[1])
    if(path==='life/edit' || path==='life/event')return {notice:'成功'}
    throw new Error(path)
  }
  const modules={vue:{...vue,onMounted(){},onBeforeUnmount(){}},'./life':life,
    './service':{api,connected,changes:{on:(key,cb)=>listeners[key]=cb}}}
  const lib={}
  panel(name=>modules[name]??{},lib)
  const ui=lib.default.setup({branch},{expose(){},emit(){}})
  await ui.load()
  const writes=()=>calls.filter(([,body])=>!!body)
  return {ui,calls,writes,connected}
}
test('生活面板默认本人，作者数据和他人投影不能作为本人快照',async()=>{
  const {ui,calls,writes}=await site()
  assert.deepEqual(calls,[[`life/${branch}?viewer=me`,undefined]])
  assert.equal(ui.author.value,false)
  assert.equal(ui.actor.value,undefined)
  await ui.edit({action:'slots'})
  await ui.event({action:'approve'})
  await ui.plan({action:'speak'})
  assert.equal(writes().length,0)
  for(const view of [state('author'),state(actor),{...state(),branchId:id()}]){
    const bad=await site(()=>view)
    assert.equal(bad.ui.view.value,undefined)
    assert.equal(bad.ui.ready.value,false)
  }
})
test('身份切换立即清除作者数据，迟到回包不能扩大人物知情',async()=>{
  const pending=Promise.withResolvers()
  const {ui,calls}=await site(p=>p.endsWith('=author')?pending.promise:undefined)
  ui.identity('author')
  assert.equal(ui.view.value,undefined)
  ui.identity(actor)
  await next()
  pending.resolve(state('author'))
  await next()
  assert.equal(ui.view.value.viewerId,actor)
  assert.equal(ui.view.value.actors[0].profile,undefined)
  assert.ok(calls.every(([path])=>path!=='providers'))
})
test('个人活动携带本人视角，其他人物只读，作者单项审批使用当前分支版本',async()=>{
  const {ui,writes}=await site()
  const command={id:id(),revision:id(),action:'enter'}
  await ui.event(command)
  assert.deepEqual(writes(),[['life/event',{branchId:branch,viewer:'me',stamp:token,command}]])
  ui.identity(actor)
  await next()
  await ui.event({...command,action:'summary'})
  assert.equal(writes().length,1)
  ui.identity('author')
  await next()
  await ui.event({...command,action:'approve'})
  assert.deepEqual(writes()[1],['life/event',{branchId:branch,viewer:'author',stamp:token,command:{...command,action:'approve'}}])
})
test('生活请求需单独批准内容与超额费用，连击只确认一次，候选采纳保留特殊安排',async()=>{
  const request=id(),result=Promise.withResolvers(),proposal=[{id:id(),kind:'work'},{id:id(),kind:'rest'}]
  const {ui,writes}=await site(p=>p==='life/preview'?
    {id:request,notice:'本地模拟',messages:[],estimate:1,needsConfirmation:true,online:false,service:'本地',model:'demo'}:
    p==='life/confirm'?result.promise:undefined)
  ui.identity('author')
  await next()
  await ui.plan({action:'schedule',actorId:actor,online:false})
  await ui.confirm()
  assert.equal(writes().length,1)
  ui.approve.value=true
  await ui.confirm()
  assert.equal(writes().length,1)
  ui.cost.value=true
  const applied=ui.confirm()
  await ui.confirm()
  assert.deepEqual(writes()[1],['life/confirm',{id:request,approve:true,confirmCost:true}])
  result.resolve({notice:'候选',slots:proposal,stamp:token})
  await applied
  assert.equal(writes().length,2)
  await ui.adopt()
  assert.deepEqual(writes()[2][1].slots.map(x=>x.kind),['work','rest','date'])
  assert.equal(writes()[2][1].actorId,actor)
  assert.equal(ui.preview.value,undefined)
  assert.equal(ui.candidate.value,undefined)
})
test('断连撤销预览，分支变化作废旧候选，重连与手动刷新不重发',async()=>{
  let stamp=token
  const {ui,writes,connected}=await site(p=>p.endsWith('=author')?state('author',stamp):
    p==='life/preview'?{id:id(),notice:'本地模拟',online:false,messages:[],service:'本地',model:'demo',estimate:1}:
    p==='life/confirm'?{notice:'候选',stamp,slots:[{id:id(),kind:'work'}]}:undefined)
  ui.identity('author')
  await next()
  const cmd={action:'schedule',actorId:actor,online:false}
  await ui.plan(cmd)
  ui.approve.value=true
  connected.value=false
  await next()
  assert.equal(ui.preview.value,undefined)
  connected.value=true
  await next()
  await ui.confirm()
  assert.equal(writes().length,1)
  await ui.plan(cmd)
  ui.approve.value=true
  await ui.confirm()
  assert.ok(ui.candidate.value)
  stamp=id()
  await ui.load(true)
  await ui.adopt()
  assert.equal(ui.candidate.value,undefined)
  assert.equal(writes().length,3)
})
test('模拟请求不得接受替换成在线服务的预览，未知结果先只读核对',async()=>{
  const {ui,writes}=await site(p=>p==='life/preview'?
    {id:id(),notice:'在线',online:true,messages:[],service:'其他',model:'未知',estimate:1}:
    p==='life/event'?Promise.reject(new TypeError()):undefined)
  ui.identity('author')
  await next()
  await ui.plan({action:'speak',actorId:actor,online:false})
  assert.equal(ui.preview.value,undefined)
  await ui.load(false,true)
  await ui.event({action:'simulate'})
  assert.match(ui.error.value,/不会自动重发/)
  await ui.event({action:'simulate'})
  await ui.load(false,true)
  assert.equal(writes().length,2)
})
test('事件卡按来源列出可见动作，转述只发精确操作字段，人物不能审批',()=>{
  const emitted=[],lib={}
  events(name=>({vue,'./life':life})[name]??{},lib)
  const item={id:id(),revision:id(),people:[actor],allowed:['share','approve','summary']}
  for(const viewer of ['author','me',actor]){
    const ui=lib.default.setup({view:state(viewer),viewer,activity:false},{emit:(k,v)=>emitted.push([k,v]),expose(){}})
    assert.deepEqual(ui.permitted(item),viewer==='author'?item.allowed:viewer==='me'?['summary']:[])
    ui.review(item,'share')
    ui.value.value='午餐偶遇'
    ui.to.value=me
    ui.accept(item)
  }
  assert.deepEqual(emitted,[['event',{action:'share',id:item.id,revision:item.revision,text:'午餐偶遇',actor,viewer:me}]])
})

test('旁观只读本人获准的转述片段，视图越界或身份错配不得呈现',async()=>{
  const excerpt={kind:'heard',state:'occurred',text:'午餐相遇',place:'',people:[],personal:[],scene:[],allowed:[]}
  const observer={...state(),observer:true,viewerId:null,actors:[],rooms:[],events:{items:[excerpt]},pending:0,rounds:[]}
  const {ui,writes}=await site(p=>p.endsWith('=observer')?observer:undefined)
  ui.identity('observer')
  await next()
  assert.equal(ui.ready.value,true)
  assert.deepEqual(ui.available.value,['now','events'])
  assert.equal(ui.view.value.events.items[0].text,'午餐相遇')
  for(const action of ['plan','act','summary','enter','approve','share'])await ui.event({action})
  assert.equal(writes().length,0)
  assert.equal(life.canRead(observer,branch,'me'),false)
  for(const extra of [{allowed:['act']},{kind:'daily'},{place:'另有约定'},{personal:[{feeling:'私密'}]},{scene:['活动原文']},{people:[actor]}]){
    assert.equal(life.canRead({...observer,events:{items:[{...excerpt,...extra}]}},branch,'observer'),false)
  }
})

test('沉浸活动私有文字不等于公开选择，更改选择清除确认，草稿不保存批准',()=>{
  const lib={},emitted=[]
  events(name=>({vue,'./life':life})[name]??{},lib)
  const item={id:id(),revision:id(),people:[me,actor],allowed:['act','finish']}
  const view={...state(),events:{items:[item]}}
  const create=()=>lib.default.setup({view,viewer:'me',activity:true},{expose(){},emit:(_,cmd)=>emitted.push(cmd)})
  const privateOnly=create()
  privateOnly.review(item,'act')
  privateOnly.value.value='共同记录 · 这仍是私有原文'
  privateOnly.accept(item)
  assert.deepEqual(emitted,[{id:item.id,revision:item.revision,action:'act',text:privateOnly.value.value}])
  const publicAction=create()
  publicAction.review(item,'act')
  publicAction.outcome.value='assist'
  publicAction.accept(item)
  assert.equal(publicAction.dirty.value,true)
  assert.equal(emitted.length,1)
  publicAction.checked.value=true
  publicAction.outcome.value='observe'
  assert.equal(publicAction.checked.value,false)
  publicAction.accept(item)
  publicAction.checked.value=true
  publicAction.accept({...item,revision:id()})
  assert.equal(emitted.length,1)
  assert.equal(publicAction.fields.value.公开行动,'一起观察周围')
  assert.ok(!Object.values(publicAction.fields.value).some(x=>typeof x!=='string'))
  publicAction.accept(item)
  assert.deepEqual(emitted[1],{id:item.id,revision:item.revision,action:'act',outcome:'observe'})
  const both=create()
  both.review(item,'act')
  both.value.value='我的私有行动'
  both.outcome.value='rest'
  both.checked.value=true
  both.accept(item)
  assert.deepEqual(emitted[2],{id:item.id,revision:item.revision,action:'act',outcome:'rest',text:'我的私有行动'})
})
