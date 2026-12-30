import {test} from 'node:test'
import assert from 'node:assert/strict'
import {readFileSync} from 'node:fs'
import {setImmediate as next} from 'node:timers/promises'
import {compileScript,parse} from 'vue/compiler-sfc'
import * as vue from 'vue'
import ts from 'typescript'

const file=readFileSync(new URL('../ExampleDialog.vue',import.meta.url),'utf8')
const script=compileScript(parse(file).descriptor,{id:'example'}).content
const code=ts.transpileModule(script,{compilerOptions:{module:ts.ModuleKind.CommonJS,target:ts.ScriptTarget.ES2022}}).outputText
const component=new Function('require','exports',code)
const id=()=>crypto.randomUUID()
const offer={batchId:null,roles:[{},{},{}],version:'素材一',revision:'a'.repeat(64),worldName:'九州仙途',
  groupName:'听雨阁',canVisit:false,canRemove:false,blockers:[],archived:[],conflicts:[]}
const active={...offer,batchId:id(),worldId:id(),branchId:id(),groupId:id(),revision:'b'.repeat(64),canVisit:true,canRemove:true}
function site(route,prepare=async()=>true){
  const calls=[],events=[],connected=vue.ref(true)
  const api=async(path,cmd)=>{
    calls.push({path,cmd:cmd && JSON.parse(JSON.stringify(cmd))})
    return route(path,cmd)
  }
  const modules={vue:{...vue,onBeforeUnmount(){}},'./service':{api,connected}}
  const lib={}
  component(name=>modules[name]??{},lib)
  const ui=lib.default.setup({prepare,refresh:async()=>{events.push('refresh')}},
    {expose(){},emit:(...args)=>events.push(args)})
  ui.dialog.value={open:false,showModal(){this.open=true},close(){this.open=false}}
  return {ui,calls,events,connected}
}

test('示例预览取消、保存失败、响应缺字段都不能提交',async()=>{
  for(const [ready,view] of [[false,offer],[true,{...offer,revision:''}],[true,{...offer,batchId:undefined}]]){
    const {ui,calls}=site(()=>view,async()=>ready)
    ui.open()
    await next()
    assert.ok(ui.error.value)
    await ui.confirm()
    assert.equal(calls.length,Number(ready))
    assert.ok(calls.every(c=>!c.cmd))
  }
  const held=Promise.withResolvers()
  const {ui,calls}=site(()=>held.promise)
  ui.open()
  await next()
  ui.close()
  held.resolve(offer)
  await next()
  await ui.confirm()
  assert.equal(ui.item.value,undefined)
  assert.deepEqual(calls,[{path:'examples',cmd:undefined}])
})

test('示例导入双击只提交一次，丢回包后关闭重开仅按原命令查回执',async()=>{
  const held=Promise.withResolvers()
  const {ui,calls,events}=site((path,cmd)=>!cmd?offer:path==='examples'?held.promise:{...active,receiptBatchId:active.batchId})
  ui.open()
  await next()
  const pending=ui.confirm()
  await ui.confirm()
  ui.close()
  assert.equal(ui.dialog.value.open,true)
  held.reject(new TypeError())
  await pending
  assert.ok(ui.pending.value)
  assert.equal(calls.length,2)
  ui.close()
  ui.open()
  await next()
  assert.equal(calls[2].path,'examples/status')
  assert.deepEqual(calls[2].cmd,calls[1].cmd)
  assert.ok(calls[1].cmd.operationId)
  assert.equal(calls[1].cmd.action,'import')
  assert.equal(calls[1].cmd.revision,offer.revision)
  assert.equal(ui.pending.value,undefined)
  ui.visit(true)
  assert.deepEqual(events,['refresh',['visit',active.worldId,active.branchId,active.groupId]])
})

test('移除预览发现批次替换或作者改动，不能沿用旧确认',async()=>{
  for(const changed of [{...active,batchId:id()},{...active,canRemove:false,blockers:['已有发言']}]){
    let times=0
    const {ui,calls}=site(()=>++times===1?active:changed)
    ui.open()
    await next()
    await ui.confirm()
    await ui.preview(true)
    await ui.confirm()
    assert.equal(calls.length,2)
    assert.ok(calls.every(c=>!c.cmd))
    assert.ok(ui.error.value || ui.item.value.blockers.length)
  }
})

test('移除断线重连后重新预览，回执确认前不能再次导入',async()=>{
  const {ui,calls,connected}=site((path,cmd)=>!cmd?active:{...offer,receiptBatchId:active.batchId})
  ui.open()
  await next()
  await ui.preview(true)
  connected.value=false
  await next()
  await ui.confirm()
  assert.equal(ui.item.value,undefined)
  connected.value=true
  await next()
  await ui.confirm()
  assert.equal(ui.removing.value,false)
  assert.ok(calls.every(c=>!c.cmd))
  await ui.preview(true)
  await ui.confirm()
  await ui.confirm()
  assert.equal(ui.removed.value,true)
  assert.equal(calls.filter(c=>c.cmd).length,1)
  assert.equal(calls.at(-1).cmd.batchId,active.batchId)
  assert.equal(calls.at(-1).cmd.action,'remove')
})

test('移除提交后断流只回读，旧回执不显示新批次已移除',async()=>{
  const newer={...active,batchId:id(),worldId:id(),branchId:id(),groupId:id()}
  const {ui,calls,events}=site((path,cmd)=>{
    if(!cmd)return active
    if(path==='examples')throw new TypeError()
    return {...newer,receiptBatchId:active.batchId}
  })
  ui.open()
  await next()
  await ui.preview(true)
  await ui.confirm()
  await ui.confirm(true)
  assert.equal(calls.at(-1).path,'examples/status')
  assert.deepEqual(calls.at(-1).cmd,calls.at(-2).cmd)
  assert.equal(ui.removed.value,false)
  assert.equal(ui.item.value.batchId,newer.batchId)
  ui.visit(false)
  assert.deepEqual(events,['refresh',['visit',newer.worldId,newer.branchId,null]])
})
