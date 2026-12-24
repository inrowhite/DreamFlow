import {test} from 'node:test'
import assert from 'node:assert/strict'
import {combine,sendKey,visibleRooms} from '../chat.ts'

test('chat defaults to Ctrl+Enter and supports Enter with Shift for newline',()=>{
  const press={key:'Enter',ctrlKey:true}
  assert.ok(sendKey(press,false,false))
  assert.ok(!sendKey({...press,ctrlKey:false},false,false))
  assert.ok(sendKey({...press,ctrlKey:false},true,false))
  assert.ok(!sendKey({...press,ctrlKey:false,shiftKey:true},true,false))
  for(const extra of [{altKey:true},{metaKey:true},{isComposing:true},{keyCode:229},{repeat:true},{key:'x'}]){
    assert.ok(!sendKey({...press,...extra},false,false))
  }
  assert.ok(!sendKey(press,false,true))
})
test('chat overlapping pages and duplicated notifications keep sequence order and identity',()=>{
  const room={id:'a',history:1}
  const line=sequence=>({sequence,id:String(sequence)})
  const first=[3,4].map(line)
  const before={room,items:[1,2,3].map(line)}
  const after={room,items:[4,5].map(line)}
  const merged=combine(combine(combine(first,after,room),before,room),after,room)
  assert.deepEqual(merged,[1,2,3,4,5].map(line))
  assert.equal(combine(first,{...after,room:{id:'b'}},room),first)
  assert.deepEqual(combine(merged,{room:{...room,history:2},items:[line(5)]},room),[line(5)])
})
test('chat search only uses visible labels and locations',()=>{
  const room={world:'九州仙途',id:'abc1234',label:'药商',branch:'旧梦',actorId:'隐藏标识',name:'圣女',recent:'不可搜索的正文'}
  for(const q of ['药','仙途','旧梦','ABC123'])assert.deepEqual(visibleRooms([room],q),[room])
  for(const q of ['隐藏','圣女','正文'])assert.deepEqual(visibleRooms([room],q),[])
})
