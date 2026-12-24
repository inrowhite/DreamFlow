import {test} from 'node:test'
import assert from 'node:assert/strict'
import {personKeys,worldKeys,selectedKeys,totals,pendingJob,creationStep,resultSummary,readyChoices,needsIdeaChoice,creationTexts} from '../creation.ts'

test('修改范围不包含图片、权限或关系',()=>{
  assert.deepEqual(personKeys,['name','basic','appearance','personality','history','belief','speech','life'])
  assert.deepEqual(worldKeys,['name','background','rules'])
})
test('创作恢复只投影文字，附加片段有独立标识',()=>{
  const m={name:'渡口',idea:'月落',focus:'守渡人',avatar:'img',background:'背景',rules:'规则'}
  assert.deepEqual(creationTexts(m),{'名称':'渡口','灵感与补充要求':'月落','世界背景':'背景','世界规则':'规则'})
  assert.deepEqual(creationTexts({...m,archive:{confirmService:true,fragments:[
    {section:'basic',text:'年少',providerId:'provider'},{section:'basic',text:'附加',visibility:'author'}]}}),
    {'名称':'渡口','灵感与补充要求':'月落','已选方向':'守渡人','基础资料 · 片段 1':'年少','基础资料 · 片段 2':'附加'})
})
test('批量采纳排除冲突、相同、已经处理及未知状态',()=>{
  const items=['accepted','ready','conflict','same','other'].map((state,key)=>({key,state}))
  assert.deepEqual(selectedKeys({items}),[1])
})
test('草稿费用分账，未知保留待核对',()=>{
  const base={billing:'settled',currency:'CNY',amount:0.001,online:true}
  assert.deepEqual(totals([base,base,{...base,online:false},{...base,billing:'pending',amount:null},
    {...base,billing:'released',amount:null}]),['在线 · CNY 0.002 · 1 笔未结算','模拟 · CNY 0.001'])
})

const job=(purpose,accepted=[],items=[])=>({purpose,stage:'finished',accepted,items,dismissed:false})
const ready=key=>({key,state:'ready'})
test('选择方向只推进到生成档案，记录不会误报为已填入',()=>{
  const directions=job('Directions',['a','c'])
  assert.equal(resultSummary(directions),'已选用 · 方向一、方向三')
  assert.equal(creationStep(true,false,false),'direction')
  assert.equal(creationStep(true,true,false),'generate')
  assert.equal(creationStep(true,true,false,'Directions'),'direction')
  assert.equal(creationStep(true,false,false,'CreateCharacter'),'generate')
  assert.equal(creationStep(true,true,false,undefined,directions),'generate')
  assert.equal(pendingJob([directions]),undefined)
})
test('恢复草稿只展示当前可处理任务，刷新后不能选择失效方向',()=>{
  const draft=job('ReviseCharacter',[],[ready('history')])
  const paths=job('Directions',[],[ready('a'),{key:'b',state:'conflict'}])
  assert.equal(pendingJob([{...paths,dismissed:true},job('Directions',['c']),draft]),draft)
  assert.deepEqual(readyChoices(paths,['b','a','c']),['a'])
  assert.equal(pendingJob([{...draft,stage:'reserved',items:[]},paths]).stage,'reserved')
})
test('可改选的历史方向不会被当成待处理结果',()=>{
  const prior=job('Directions',['a'],['a','b','c'].map(ready))
  const pending=job('Directions',[],['a','b','c'].map(ready))
  assert.equal(pendingJob([prior,pending]),pending)
  assert.equal(pendingJob([prior]),undefined)
  assert.deepEqual(readyChoices(prior,['b','c']),['b','c'])
  assert.match(resultSummary(prior),/回看或改选/)
  const blocked=job('Directions',['a'],[{key:'b',state:'readonly'}])
  assert.deepEqual(readyChoices(blocked,['b']),[])
  assert.match(resultSummary(blocked),/仅回看/)
  assert.match(resultSummary({...blocked,items:[],notice:'副本已过期'}),/过期/)
})
test('仅新建空档案有灵感时提示，姓名和图片不能跳过确认',()=>{
  const d={kind:'person',content:{idea:' 一句灵感 ',name:'',archive:{fragments:[{text:'  '}]}}}
  assert.ok(needsIdeaChoice(d))
  assert.ok(needsIdeaChoice({...d,content:{...d.content,name:'青',portrait:'img'}}))
  assert.ok(!needsIdeaChoice({...d,cardId:'id'}))
  assert.ok(!needsIdeaChoice({...d,kind:'world'}))
  assert.ok(!needsIdeaChoice({...d,content:{...d.content,idea:' '}}))
  d.content.archive.fragments.push({text:'已有经历'})
  assert.ok(!needsIdeaChoice(d))
})
test('部分填入、原稿冲突与正式保存步骤彼此独立',()=>{
  const saved=job('CreateCharacter',['history'])
  const partial={...saved,items:[ready('basic')]}
  const conflict={...saved,items:[{key:'name',state:'conflict'}]}
  assert.equal(creationStep(true,true,false,undefined,partial),'review')
  assert.equal(creationStep(true,true,false,undefined,conflict),'review')
  assert.equal(resultSummary(partial),'1 项待填入')
  assert.match(resultSummary(conflict),/核对/)
  assert.equal(creationStep(true,true,false,undefined,saved),'save')
  assert.equal(creationStep(true,false,true),'generate')
  assert.equal(creationStep(false,false,false),'generate')
  assert.equal(creationStep(false,false,false,undefined,job('InitializeWorld',[],[ready('rules')])),'review')
})
