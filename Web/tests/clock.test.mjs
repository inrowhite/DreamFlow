import {test} from 'node:test'
import assert from 'node:assert/strict'
import {readFileSync} from 'node:fs'
import {setImmediate as next} from 'node:timers/promises'
import {compileScript,parse} from 'vue/compiler-sfc'
import * as vue from 'vue'
import ts from 'typescript'

const source=readFileSync(new URL('../ClockPanel.vue',import.meta.url),'utf8')
const script=compileScript(parse(source).descriptor,{id:'clock'}).content
const code=ts.transpileModule(script,{compilerOptions:{module:ts.ModuleKind.CommonJS,target:ts.ScriptTarget.ES2022}}).outputText
const setup=new Function('require','exports','window','document',code)
const id=()=>crypto.randomUUID()
const choice=()=>({id:id(),worldId:id(),worldRevision:id(),branchRevision:id(),world:'河岸',name:'生活',
  label:'清晨',mode:'real',offline:'advance',story:'2032-03-30T06:15:00',paused:false,notice:''})
const a=choice(),b=choice(),state={revision:id(),activeId:a.id,sleeping:false,choices:[a,b]}
async function start(route){
  const calls=[],connected=vue.ref(true),listeners={}
  const api=async(path,cmd)=>{
    assert.equal(path,'clock')
    calls.push(cmd)
    return route(cmd,calls.length)
  }
  const modules={vue:{...vue,onBeforeUnmount(){}},'./service':{api,connected,changes:{on:(key,cb)=>listeners[key]=cb}}}
  const lib={}
  setup(name=>modules[name]??{},lib,{setInterval(){return 1},clearInterval(){}},{activeElement:{isConnected:true,focus(){}}})
  const ui=lib.default.setup({catalog:[]},{expose(){},emit(){}})
  ui.dialog.value={showModal(){},close(){},querySelector(){}}
  await next()
  return {ui,calls,connected,listeners}
}

test('时钟只允许选取真实生活分支，展示同名编号，取消不提交',async()=>{
  const {ui,calls}=await start(()=>state)
  ui.open('life')
  await next()
  assert.equal(ui.target.value,undefined)
  ui.review('select')
  await ui.submit('select')
  assert.equal(ui.confirmation.value,undefined)
  ui.choose(b.id)
  assert.ok(ui.name(a).includes(a.id.slice(0,8)))
  ui.review('select')
  assert.equal(ui.confirmation.value,'select')
  ui.cancel()
  await ui.submit('select')
  assert.equal(ui.current.value.id,a.id)
  assert.deepEqual(calls,[undefined,undefined])
})

test('保留时间时传 null，切换带双方修订，连击不重复提交',async()=>{
  const held=Promise.withResolvers()
  const {ui,calls}=await start(cmd=>cmd?held.promise:state)
  ui.open(b.id)
  await next()
  ui.review('select')
  const applying=ui.submit('select')
  await ui.submit('select')
  assert.deepEqual(calls.filter(Boolean),[{
    revision:state.revision,activeId:a.id,activeWorldRevision:a.worldRevision,
    branchId:b.id,worldId:b.worldId,worldRevision:b.worldRevision,branchRevision:b.branchRevision,
    action:'select',settings:{label:b.label,mode:b.mode,offline:b.offline,story:null}
  }])
  held.resolve({...state,revision:id(),activeId:b.id})
  await applying
  assert.equal(ui.current.value.id,b.id)
})

test('首次设置必须指定起点，编辑他处时暂停仍只针对原后台',async()=>{
  const blank={...b,story:null}
  const {ui,calls}=await start(cmd=>({...state,choices:[{...a,paused:!!cmd},blank]}))
  ui.open(b.id)
  await next()
  ui.review('select')
  await ui.submit('save')
  assert.equal(calls.filter(Boolean).length,0)
  ui.story.value='2038-02-03T06:00'
  await ui.submit('pause')
  assert.equal(calls.at(-1).branchId,a.id)
  assert.equal(calls.at(-1).settings,undefined)
  assert.equal(ui.current.value.paused,true)
  await ui.submit('save')
  assert.equal(calls.at(-1).branchId,b.id)
  assert.equal(calls.at(-1).settings.story,'2038-02-03T06:00:00')
})

test('托盘或另一窗口修改使旧确认失效，断连重连不会再用旧确认',async()=>{
  let view=state
  const {ui,calls,listeners,connected}=await start(()=>view)
  ui.open(b.id)
  await next()
  ui.review('select')
  view={...state,revision:id()}
  listeners.clock()
  await next()
  assert.equal(ui.stale.value,true)
  assert.equal(ui.confirmation.value,undefined)
  await ui.submit('select')
  await ui.read(false,true)
  ui.review('select')
  connected.value=false
  await next()
  connected.value=true
  await next()
  await ui.submit('select')
  assert.equal(ui.confirmation.value,undefined)
  assert.equal(calls.filter(Boolean).length,0)
})

test('丢回包后只读核对，保留编辑输入，迟到的旧读取不能覆盖',async()=>{
  const held=Promise.withResolvers()
  const latest={...state,revision:id(),activeId:b.id}
  let actual=state
  const {ui,calls,listeners}=await start((cmd,n)=>{
    if(n===3)return held.promise
    if(cmd){actual=latest;throw new TypeError()}
    return actual
  })
  ui.open(b.id)
  await next()
  listeners.clock()
  ui.label.value='保留输入'
  ui.review('select')
  await ui.submit('select')
  assert.match(ui.error.value,/尚未确认/)
  await ui.submit('select')
  await ui.read(false,true)
  held.resolve(state)
  await next()
  assert.equal(ui.current.value.id,b.id)
  assert.equal(ui.label.value,'保留输入')
  assert.equal(calls.filter(Boolean).length,1)
})
