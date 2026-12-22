import { test } from 'node:test'
import assert from 'node:assert/strict'
import { initial, normalize } from '../layout.ts'

test('alpha.1 未标版本的合法草稿可恢复',()=>{
  const legacy=initial()
  delete legacy.schema
  legacy.drafts['0//']={text:'原文',caret:1,scroll:0}
  assert.deepEqual(normalize(legacy),{state:{...legacy,schema:1},repaired:false})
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
  assert.throws(()=>normalize({schema:2}))
})
