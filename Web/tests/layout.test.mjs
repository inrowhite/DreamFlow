import { test } from 'node:test'
import assert from 'node:assert/strict'
import { initial, normalize } from '../layout.ts'

test('alpha.1 未标版本的合法草稿可恢复',()=>{
  const legacy=initial()
  delete legacy.schema
  legacy.drafts['0//']={text:'原文',caret:1,scroll:0}
  assert.deepEqual(normalize(legacy),{state:{...legacy,schema:2},repaired:false})
})
test('局部修复非法索引、重复标签、未知来源和越界位置',()=>{
  const broken={active:99,tabs:[2,2,null,42],width:-5,views:[{world:'missing'}],
    drafts:{'0//':{text:'保留',caret:300,scroll:-1},'1//':null,'0/unknown/x':{text:'隔离'}}}
  const {state,repaired}=normalize(broken)
  assert.ok(repaired)
  assert.deepEqual(state.tabs,[2,0])
  assert.equal(state.active,0)
  assert.equal(state.views.length,6)
  assert.equal(state.width,320)
  assert.deepEqual(state.drafts,{'0//':{text:'保留',caret:2,scroll:0}})
})
test('非对象安全回退，未来版本拒绝写入',()=>{
  for (const bad of [null,[],{},42,{drafts:null}]) assert.ok(normalize(bad).repaired)
  assert.throws(()=>normalize({schema:3}))
})

test('格式 1 保留示例分支和旧随手记，切换真实目录不改绑',()=>{
  const old={...initial(),schema:1,active:1,tabs:[0,1]}
  old.views[1]={world:'demo-1',branch:'life',scroll:42}
  old.drafts['1/demo-1/life']={text:'旧草稿',caret:2,scroll:1}
  const {state}=normalize(old)
  assert.equal(state.schema,2)
  assert.deepEqual(state.drafts,old.drafts)
  assert.deepEqual(state.views,old.views)
})

test('离线恢复保留两个同类对象标签、各自分支和草稿',()=>{
  const a=crypto.randomUUID(), b=crypto.randomUUID(), life=crypto.randomUUID()
  const state=initial()
  state.active=a
  state.tabs=[0,a,b]
  state.objects[a]={world:a,branch:life,scroll:37}
  state.objects[b]={world:b,branch:'',scroll:4}
  state.recent=[b,a]
  state.drafts['0/'+a+'/'+life]={text:'独立',caret:1,scroll:0}
  assert.deepEqual(normalize(state),{state,repaired:false})
})

test('未提交世界编辑按原操作标识恢复，损坏草稿局部隔离',()=>{
  const state=initial()
  state.worldDraft={operationId:crypto.randomUUID(),action:'create',name:'九州',background:'未提交',
    rules:'',isSpace:false,isMain:true,purpose:'creation',sources:[],includeBranches:false}
  assert.deepEqual(normalize(state),{state,repaired:false})
  const bad=normalize({...state,worldDraft:{...state.worldDraft,operationId:'broken'}})
  assert.ok(bad.repaired)
  assert.equal(bad.state.worldDraft,null)
})

test('复制草稿保留来源版本，旧草稿不得自动绑定当前人物修订',()=>{
  const state=initial()
  const draft={operationId:crypto.randomUUID(),action:'copy',name:'副本',worldId:crypto.randomUUID(),
    revision:crypto.randomUUID(),background:'',rules:'',isSpace:false,isMain:false,
    purpose:'life',sources:[],includeBranches:true}
  state.worldDraft=draft
  assert.equal(normalize(state).state.worldDraft.peopleRevision,undefined)
  state.worldDraft={...draft,peopleRevision:crypto.randomUUID()}
  assert.deepEqual(normalize(state).state.worldDraft,state.worldDraft)
  assert.equal(normalize({...state,worldDraft:{...draft,peopleRevision:'invalid'}}).state.worldDraft,null)
})

test('世界封面草稿仅接受资源标识，兼容主动移除',()=>{
  const state=initial()
  const draft={operationId:crypto.randomUUID(),action:'edit',name:'示例',background:'',rules:'',
    isSpace:false,isMain:false,purpose:'life',sources:[],includeBranches:false}
  for(const id of [crypto.randomUUID(),null]) {
    state.worldDraft={...draft,cover:{id}}
    assert.deepEqual(normalize(state).state.worldDraft,state.worldDraft)
  }
  state.worldDraft={...draft,cover:{id:'data:image/png;base64,AAAA'}}
  assert.equal(normalize(state).state.worldDraft,null)
})
