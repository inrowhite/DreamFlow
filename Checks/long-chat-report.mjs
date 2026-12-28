// 只读合成轨迹。重新按 UTF-8 计算完整轮组、保守预留和模拟用量，不依赖 C# 估算结果。
import { readFileSync, writeFileSync } from 'node:fs'
import assert from 'node:assert/strict'

const [file, target] = process.argv.slice(2)
if (!target) throw Error('用法：node Checks/long-chat-report.mjs 轨迹.jsonl 新结果.json')
const rows = readFileSync(file,'utf8').trim().split(/\r?\n/).map(JSON.parse)
const book = JSON.parse(readFileSync(new URL('chat-quality.v1.json', import.meta.url),'utf8'))
const bytes = s => Buffer.byteLength(s,'utf8')
const quote = n => n / 1e6
const ledger = [], totals = [], seen = new Set()
let index = 0
function unique(id) {
  assert.match(id,/^[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}$/i)
  assert(!seen.has(id))
  seen.add(id)
}
for (const option of [false,true]) {
  for (const size of [15,60,240,96,207,...(option?[]:[0,-1,-2])]) {
    const scene = '3C/'+(option?'协商':'长聊')+size
    const next = kind => {
      const r = rows[index++]
      assert(r, '缺少第 '+index+' 行 '+scene+' '+kind)
      assert.deepEqual([r.version, r.scene, r.data.kind],['九州仙途/B2.1', scene, kind])
      return r.data
    }
    const rate = [60,207].includes(size) ? 2 : 1
    const cap = (option ? [39000,78000] : [244000,487000])[rate-1]
    const history = []
    let sum = 0, stop = 0, basis
    const cost = start => history.slice(start-1).reduce((n,g) => n + bytes(g[0]) + bytes(g[1]) + 32, 0)
    for (let i=1; i <= (option?4:25); i++) {
      const q = book.scenes['B2-08']
      const input = option ? book.scenes['B2-03'][i-1] : i===1?q[0]:i===12?q[1]:
        i>=23?q[2]+'\n🌙':'沿路记 '+String(i).padStart(2,'0')+'\n🌙'+'竹'.repeat(48)
      const min = (option?1530:1524)+bytes(input)
      const preview = capacity => {
        const d = next('预览'), v = d.preview, req = v.quote.request
        const msg = v.payload.messages
        const stable = [d.ids.room,d.ids.subject,d.ids.user,d.ids.edition,req.provider,v.quote.providerRevision,msg[0],d.ids.grant]
        if (!basis) { basis=stable; unique(d.ids.room) }
        assert.deepEqual(stable,basis)
        assert.deepEqual([d.me,d.actor,d.relation,d.enabled,d.input,d.context],['陆遥',book.actors[+option].name,'熟悉',true,input,capacity])
        assert.equal(min,512+64+bytes(msg[0].content)+bytes(input))
        let first = 1
        while (first<i && min+cost(first)>capacity) first++
        const keep=history.slice(first-1).flatMap(([a,b])=>[{role:'user',content:a},{role:'assistant',content:b}])
        assert.deepEqual(msg,[{role:'system',content:msg[0].content},...keep,{role:'user',content:input}])
        assert.deepEqual(v.payload,d.expected)
        assert.deepEqual([v.payload.stream,v.payload.stream_options.include_usage,v.payload.temperature,v.payload.max_tokens],[true,true,0.7,512])
        assert.deepEqual(v.sequences,keep.map((_,k)=>2*first-1+k))
        assert.deepEqual(v.versions,keep.map(()=>1))
        const units = min+cost(first)-512
        assert.deepEqual([v.omitted,d.omitted,d.excluded.length,req.input,d.units],[2*first-2,2*first-2,2*first-2,units,units])
        unique(req.id); unique(v.id)
        assert.deepEqual([v.quote.price.input,v.quote.price.cache,v.quote.price.output,req.output,v.quote.needsConfirmation],
          [rate,rate*0.02,4*rate,512,true])
        assert.equal(v.quote.estimate,quote((units+2048)*rate))
        assert(units+512<=capacity && capacity<=8192)
        return {first:first===i?null:first,units,keep,d,v}
      }
      if (i===23) {
        const edge = min+cost(12)
        if (edge>8192) { stop=i; break }
        for(const delta of [-1,0,1]) assert.equal(preview(edge+delta).first,delta<0?13:12)
        assert.equal(next('拒绝').detail,'最小容量少一')
      }
      const capacity = i<=22 ? 8192 : min+(i===23 ? 0 : cost(i===24 ? 12 : 23))
      if(capacity>8192){stop=i; break}
      const {first,units,keep,d,v}=preview(capacity)
      const t=next('终态'), b=next('预算')
      assert.deepEqual([t.label,t.input,t.ids.preview,t.ids.chargeId,t.address,t.count,t.attempt],
        [d.name,input,v.id,v.quote.request.id,'https://east.invalid/v1/chat/completions',1,0])
      assert.deepEqual(t.post,v.payload)
      for(const k of ['turnId','taskId','operationId','attemptId','resultId','messageId','replyId']) unique(t.ids[k])
      assert.deepEqual([t.fee,t.state,t.resultState,t.adopted,t.total,t.last],['settled','applied','applied',true,i*2,i*2])
      assert.deepEqual(t.meter,{input:36,output:6,cached:10,manual:false,reasoning:null})
      assert.equal(t.amount,rate*5020/1e8)
      const reply=size>0?'记'.repeat(size/3):size===0?(i===24?'是巳时。':'🌙'+'记'.repeat((i*37)%75+1)):
        '记'.repeat(size===-1?180:i===23?300:124)
      history.push([input,reply])
      assert.deepEqual(t.versions.map(m=>[m.sequence,m.version,m.mode,m.text]),history.flat().map((x,n)=>[n+1,1,'online',x]))
      const has=(role,part)=>keep.some(m=>m.role===role && m.content.includes(part))
      const userTime=has('user','巳时'), echoTime=has('assistant','巳时'), place=has('user','桥头')
      sum+=units+2048
      assert.deepEqual(b,{kind:'预算',option,size,rate,i,capacity,keep:v.sequences,bytes:bytes(reply),amount:v.quote.estimate,
        quotes:quote(sum*rate),userTime,echoTime,place})
      assert(sum*rate<=cap)
      ledger.push({scene,i,input,capacity,first,units,bytes:b.bytes,userTime,echoTime,place,
        idle:quote(units+2048),peak:quote((units+2048)*2),idleTotal:quote(sum),peakTotal:quote(sum*2),
        rate,meter:t.meter,synthetic:t.amount,task:t.ids.taskId,charge:t.ids.chargeId,line:index-1})
    }
    const n=history.length
    assert.equal(stop,size===-1?23:size===-2?24:0)
    assert.deepEqual(next('总计'),{kind:'总计',size,option,n,stop,rate,limit:quote(cap),quotes:quote(sum*rate),sum:n*rate*5020/1e8})
    if(!option && size>=0)assert.equal(next('冷启动').exit,0)
    totals.push({scene,n,stop,idle:quote(sum),peak:quote(sum*2),rate,synthetic:n*rate*5020/1e8})
  }
}
assert.equal(index,rows.length)
assert.equal(ledger.length,215)
writeFileSync(target,JSON.stringify({totals,ledger},null,2)+'\n',{flag:'wx'})
console.table(totals)
console.log('PASS 3C',ledger.length,'内存投递，真实请求 0')
