import test from 'node:test'
import assert from 'node:assert/strict'
import { textChange, previousFill } from '../creation.ts'

test('可见删改与前后原文一致，包括表情、重复前后缀和长文',()=>{
  assert.equal(textChange('师姐救过她。船册','船册').removed,'师姐救过她。')
  assert.equal(textChange('初🌙雪','初🌟雪').removed,'🌙')
  for (const [before,after] of [['雪夜','雪雪夜'],['','新增'],['删除',''],['aa','aaaa'],['相同','相同'],
    ['前\n行一\n行二','前\n新\n行二'],['雨'.repeat(49999)+'青','雨'.repeat(49999)+'晴']]){
    const {prefix,removed,added,suffix}=textChange(before,after)
    assert.equal(prefix+removed+suffix,before)
    assert.equal(prefix+added+suffix,after)
  }
})
test('仅当前稿的有效填入生成撤回资料，方向、旧修订和冲突不可混入',()=>{
  const from={id:'a',revision:'1'},to={...from,revision:'2'}
  const j={purpose:'ReviseCharacter',resultId:'task',items:[{key:'history',before:'旧文',state:'ready'},{key:'name',state:'conflict'}]}
  assert.deepEqual(previousFill(from,j,['history'],to),{id:'a',revision:'2',resultId:'task',items:[{key:'history',text:'旧文'}]})
  for(const args of [[from,j,['history'],from],[from,j,['name'],to],[from,j,['history'],{...to,id:'b'}],
    [from,{...j,purpose:'Directions'},['history'],to]])assert.equal(previousFill(...args),undefined)
})
