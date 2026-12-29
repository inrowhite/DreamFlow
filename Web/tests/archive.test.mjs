import {test} from 'node:test'
import assert from 'node:assert/strict'
import {readFileSync} from 'node:fs'
import {setImmediate as next} from 'node:timers/promises'
import {compileScript,parse} from 'vue/compiler-sfc'
import * as vue from 'vue'
import ts from 'typescript'
import {initial,reconcileWorlds} from '../layout.ts'

// 用项目编译器运行正式组件脚本。手工释放请求，断言可见状态及实际请求次数。
function compile(name){
  const source=readFileSync(new URL('../'+name+'.vue',import.meta.url),'utf8')
  const script=compileScript(parse(source).descriptor,{id:'archive'}).content
  const code=ts.transpileModule(script,{compilerOptions:{module:ts.ModuleKind.CommonJS,target:ts.ScriptTarget.ES2022}}).outputText
  return new Function('require','exports',code)
}
const popup=compile('ArchiveDialog'),profiles=compile('PeoplePage'),chat=compile('OpenChat'),worlds=compile('WorldPage')
const a=crypto.randomUUID(),b=crypto.randomUUID(),scope=crypto.randomUUID()
const view=target=>({...target,allowed:true,name:'同名',token:crypto.randomUUID(),effects:['仍有原图'],blockers:[]})
function site(component=popup,options={},route=(path,cmd)=>view(cmd)){
  const calls=[],events=[],connected=vue.ref(true)
  const api=async(path,cmd)=>{
    calls.push([path,JSON.parse(JSON.stringify(cmd??null))])
    return route(path,cmd)
  }
  const modules={vue:{...vue,onBeforeUnmount(){}},'./service':{api,connected}}
  const lib={}
  component(name=>modules[name]??{},lib)
  const props=vue.reactive({current:a,prepare:async()=>true,...options})
  const ui=lib.default.setup(props,{expose(){},emit:(...args)=>events.push(args)})
  if(ui.dialog)ui.dialog.value={open:false,showModal(){this.open=true},close(){this.open=false}}
  return {ui,props,calls,events,connected}
}
test('先等未保存输入，保存失败不取预览，不提交',async()=>{
  const hold=Promise.withResolvers()
  const {ui,calls}=site(popup,{prepare:()=>hold.promise})
  ui.open('world',a,'archive','世界')
  assert.equal(ui.loading.value,true)
  await ui.confirm()
  hold.resolve(false)
  await next()
  assert.match(ui.error.value,/尚未保存/)
  assert.deepEqual(calls,[])
})
test('取消旧预览并快速切换同名对象，只能确认第二个对象',async()=>{
  const hold=Promise.withResolvers()
  const {ui,props,calls}=site(popup,{},(_,cmd)=>cmd.id===a?hold.promise:view(cmd))
  ui.open('card',a,'archive','原型')
  await next()
  ui.close()
  props.current=b
  await next()
  ui.open('card',b,'restore','世界版本')
  await next()
  const token=ui.impact.value.token
  hold.resolve(view(calls[0][1]))
  await next()
  assert.equal(ui.impact.value.id,b)
  assert.equal(ui.impact.value.token,token)
  assert.equal(ui.impact.value.action,'restore')
  ui.close()
  assert.deepEqual(calls.map(r=>r[0]),['archive/preview','archive/preview'])
})
test('拒绝错对象、错动作及带阻断项的删除，即使勾选也不提交',async()=>{
  for(const change of [{id:b},{action:'archive'},{kind:'world'},{token:''},{blockers:['仍有历史']},{allowed:false}]){
    const {ui,calls}=site(popup,{},(_,cmd)=>({...view(cmd),...change}))
    ui.open('private',a,'delete','私聊')
    await next()
    ui.checked.value=true
    await ui.confirm()
    assert.equal(ui.enabled.value,false)
    assert.equal(calls.length,1)
  }
})
test('删除勾选与确认分开，连击只提交一次，丢回包仅查询原回执',async()=>{
  const hold=Promise.withResolvers()
  let found=false
  const {ui,calls,events}=site(popup,{},(path,cmd)=>path==='archive/preview'?view(cmd):
    path==='archive/apply'?hold.promise:{applied:found})
  ui.open('group',a,'delete','群聊')
  await next()
  await ui.confirm()
  assert.equal(calls.length,1)
  const token=ui.impact.value.token
  ui.checked.value=true
  const one=ui.confirm()
  await ui.confirm()
  ui.close()
  assert.equal(ui.dialog.value.open,true)
  hold.reject(new TypeError())
  await one
  assert.equal(ui.enabled.value,false)
  assert.match(ui.error.value,/核对原操作/)
  await ui.perform()
  assert.equal(events.length,0)
  found=true
  await ui.perform()
  assert.equal(ui.dialog.value.open,false)
  assert.deepEqual(events,[['applied',{kind:'group',action:'delete',id:a}]])
  assert.deepEqual(calls.map(r=>r[0]),['archive/preview','archive/apply','archive/status','archive/status'])
  assert.deepEqual(calls[1][1],{...calls[0][1],operationId:calls[1][1].operationId,token})
  assert.ok(calls[1][1].operationId)
  assert.deepEqual(calls[1][1],calls[2][1])
  assert.deepEqual(calls[1][1],calls[3][1])
})
test('断线使勾选和旧预览失效，恢复连接后重新核对',async()=>{
  const {ui,connected,calls}=site()
  ui.open('world',a,'delete','空间')
  await next()
  const token=ui.impact.value.token
  ui.checked.value=true
  connected.value=false
  await next()
  assert.equal(ui.impact.value,undefined)
  assert.equal(ui.checked.value,false)
  connected.value=true
  await next()
  assert.notEqual(ui.impact.value.token,token)
  await ui.confirm()
  assert.deepEqual(calls.map(r=>r[0]),['archive/preview','archive/preview'])
})
test('提交发现新引用，保留错误并要求重新核对，旧确认不能复用',async()=>{
  let blocked=false
  const {ui,calls}=site(popup,{},(path,cmd)=>{
    if(path==='archive/preview')return blocked?{...view(cmd),allowed:false,blockers:['刚创建的副本']}:view(cmd)
    throw Object.assign(new Error('依赖已变化'),{status:400})
  })
  ui.open('world',a,'delete','世界')
  await next()
  ui.checked.value=true
  blocked=true
  await ui.confirm()
  assert.match(ui.error.value,/依赖已变化/)
  await ui.confirm()
  await ui.preview()
  assert.deepEqual(ui.impact.value.blockers,['刚创建的副本'])
  assert.equal(ui.enabled.value,false)
  assert.deepEqual(calls.map(r=>r[0]),['archive/preview','archive/apply','archive/preview'])
})
test('断连时未确认的归档，重连只查原操作',async()=>{
  const {ui,calls,connected}=site(popup,{},(path,cmd)=>{
    if(path==='archive/preview')return view(cmd)
    if(path==='archive/apply')throw new TypeError()
    return {applied:true}
  })
  ui.open('private',a,'archive','私聊')
  await next()
  await ui.confirm()
  connected.value=false
  await next()
  connected.value=true
  await next()
  assert.equal(ui.dialog.value.open,false)
  assert.deepEqual(calls.map(r=>r[0]),['archive/preview','archive/apply','archive/status'])
})
test('已删除世界清理标签、浏览和最近位置，不动示例、同名世界与失联草稿',()=>{
  const ui=initial()
  ui.tabs=[a,b]
  ui.active=a
  ui.views[1].world=a
  ui.views[0].world='demo-1'
  ui.objects[a]={world:a,branch:'',scroll:4}
  ui.recent=[a,b]
  ui.drafts['0/'+a+'/']={text:'',caret:0,scroll:0}
  ui.drafts['0/'+b+'/']={text:'原文',caret:0,scroll:0}
  reconcileWorlds(ui,new Set())
  assert.deepEqual(ui.tabs,[b,0])
  assert.deepEqual(ui.recent,[b])
  assert.equal(ui.active,0)
  assert.equal(ui.views[1].world,'')
  assert.equal(ui.views[0].world,'demo-1')
  assert.equal(ui.objects[a],undefined)
  assert.equal(ui.drafts['0/'+b+'/'].text,'原文')
})
test('世界最近与名称检索排除归档，归档筛选能找回同一对象',()=>{
  const list=[{id:a,settings:{name:'九州'},archived:true},{id:b,settings:{name:'九州'},archived:false}]
  const {ui}=site(worlds,{current:undefined,worlds:list,ui:{...initial(),recent:[a,b]}})
  ui.filter.value=1
  ui.search.value='九州'
  assert.deepEqual(ui.visible.value.map(w=>w.id),[b])
  ui.filter.value=5
  assert.deepEqual(ui.visible.value.map(w=>w.id),[a])
  assert.deepEqual(ui.active.value.map(w=>w.id),[b])
})
test('图鉴归档原型不影响独立世界版本，世界暂停与版本独立归档并存',async()=>{
  const other=crypto.randomUUID()
  const cards=[{id:a,archived:true},{id:b,worldId:scope,prototypeId:a,archived:false},{id:other,worldId:scope,prototypeId:a,archived:true}]
  const {ui,props}=site(profiles,{worlds:[{id:scope,branches:[],archived:false}]},()=>({
    cards,receivers:[],instances:[],revisions:cards.map(c=>({cardId:c.id,name:'沈清霜',number:1}))}))
  await next()
  ui.search.value='清霜'
  assert.deepEqual(ui.catalog.value,[])
  ui.versions.value=true
  assert.deepEqual(ui.catalog.value.map(c=>c.id),[b])
  ui.archived.value=true
  assert.deepEqual(ui.catalog.value.map(c=>c.id),[a,other])
  props.worlds[0].archived=true
  assert.deepEqual(ui.catalog.value.map(c=>c.id),[a,b,other])
  props.worlds[0].archived=false
  assert.deepEqual(ui.catalog.value.map(c=>c.id),[a,other])
  assert.deepEqual(ui.entryOptions.value,[])
})
test('人物卡找到原归档私聊，只导航到对应实例，不创建或恢复',async()=>{
  const card={id:a,worldId:scope},instance={id:b,branchId:'life',cardRevisionId:'r'}
  for(const readonly of [false,true]){
    const {ui,events,calls}=site(chat,{card,readonly,instance,worlds:[{id:scope,branches:[{id:'life',purpose:'life',environments:[]}]}],
      data:{cards:[card],instances:[instance],revisions:[{id:'r',cardId:a}]}},
      ()=>({items:[{id:'原会话',actorId:b,archived:true},{id:'另一会话',actorId:a,archived:true}]}))
    await ui.begin()
    assert.deepEqual(ui.previous.value.map(r=>r.id),['原会话'])
    assert.deepEqual(events,readonly?[]:[['open','原会话']])
    assert.deepEqual(calls.map(r=>r[0]),['chat/list'])
  }
})
test('原型在目标世界只剩归档版本时，不能绕过归档补建新版本',async()=>{
  const card={id:a,worldId:null},version={id:b,worldId:scope,prototypeId:a,archived:true}
  const {ui,calls}=site(chat,{card,worlds:[{id:scope,branches:[]}],
    data:{cards:[card,version],instances:[],revisions:[]}},()=>({items:[]}))
  await ui.begin()
  ui.label.value='原称呼'
  assert.equal(ui.archivedVersion.value,true)
  assert.equal(ui.blocked.value,true)
  await ui.start()
  assert.deepEqual(calls.map(r=>r[0]),['chat/list'])
})
