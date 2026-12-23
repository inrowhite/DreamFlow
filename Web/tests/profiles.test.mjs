import {test} from 'node:test'
import assert from 'node:assert/strict'
import {blank, draft, differences} from '../profiles.ts'

test('旧简介在基础组，补齐其余空组且草稿独立',()=>{
  const first={...blank('basic'),text:'旧资料',id:crypto.randomUUID()}
  const archive=draft('normal',[first],false)
  assert.equal(archive.fragments.length,7)
  assert.equal(archive.fragments[0].text,first.text)
  archive.fragments[0].text='修改'
  assert.equal(first.text,'旧资料')
  assert.deepEqual(differences([first],archive.fragments),['基础资料'])
})

test('比较能发现权限和服务版本变化，独立复制清除服务和确认',()=>{
  const original={...blank('basic'),text:'剑修',visibility:'private',providerId:crypto.randomUUID(),providerRevision:crypto.randomUUID()}
  const next=draft('major',[original],true)
  assert.equal(next.fragments[0].providerId,null)
  assert.equal(next.fragments[0].providerRevision,null)
  assert.equal(next.confirmKnowledge || next.confirmService,false)
  for(const changed of [{visibility:'public'},{providerRevision:crypto.randomUUID()}])
    assert.deepEqual(differences([original],[{...original,...changed}]),['基础资料'])
})

test('各组多片段顺序和长文本独立保留',()=>{
  const source=[{...blank('basic'),text:'灵感'},{...blank('history'),text:'雨'.repeat(50000)},
    {...blank('basic'),text:'隐秘',visibility:'author'}]
  for(const level of ['extra','normal','major','core']){
    const archive=draft(level,source,false)
    assert.deepEqual(archive.fragments.filter(f=>f.section==='basic'),[source[0],source[2]])
    assert.deepEqual(differences(source,archive.fragments),[])
  }
})
