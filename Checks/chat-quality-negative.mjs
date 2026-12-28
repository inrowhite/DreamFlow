// 将同一份轨迹的异常同时给两路输入，排除靠相互比较才发现错误的情形。
import { readFileSync, writeFileSync, mkdtempSync, existsSync, rmSync } from 'node:fs'
import { spawnSync } from 'node:child_process'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { fileURLToPath } from 'node:url'
import assert from 'node:assert/strict'

const [file, long] = process.argv.slice(2)
const reporter = name => fileURLToPath(new URL(name, import.meta.url))
const sample = path => readFileSync(path,'utf8').trim().split(/\r?\n/).map(JSON.parse)
const kind = (rows, k) => rows.find(x => x.data.kind === k).data
const first = r => r[1].data
function exercise(path, useLong, cases) {
  const rows = sample(path)
  const dir = mkdtempSync(join(tmpdir(), 'DreamFlow-report-'))
  try {
    const source = join(dir,'input.jsonl')
    const output = join(dir,'result')
    const legacy = !useLong && !rows.some(r => r.data.kind === '作者处置')
    function run(data, path) {
      writeFileSync(source,data.map(r=>JSON.stringify(r)).join('\n')+'\n')
      const args = useLong ? [reporter('long-chat-report.mjs'),source,path] :
        [reporter('chat-quality-report.mjs'),source,source,path,...(legacy?['--legacy']:[])]
      return spawnSync(process.execPath,args,{encoding:'utf8'})
    }
    const valid = run(rows,join(dir,'valid'))
    assert.equal(valid.status,0,valid.stderr)
    console.log('PASS 正常对照',useLong?'3C':legacy?'B2.1 历史':'B2.1 含处置')
    for(const [name,mutate] of Object.entries(cases)){
      const test=structuredClone(rows)
      mutate(test)
      const child=run(test,output)
      assert(child.status===1 && child.stderr.includes('AssertionError') && !existsSync(output),name)
      console.log('PASS 拒绝',name)
    }
  } finally { rmSync(dir,{recursive:true,force:true}) }
}
const changes={
  '漏终态':r=>r.splice(1,1),
  '预览错绑':r=>first(r).ids.preview=r[2].data.preview.id,
  '重复投递':r=>first(r).count=2,
  '实付不符':r=>first(r).amount=1.23,
  '整轮缺失':r=>r.splice(0,2),
  '任务复用':r=>first(r).ids.taskId=r[3].data.ids.taskId,
  '当前问变动':r=>first(r).post.messages.at(-1).content='错',
  '没有用量却记零':r=>r.find(x=>x.data.fee==='pending').data.amount=0,
  '试聊少投':r=>kind(r,'人物试聊').count=0,
  '缓存错报':r=>first(r).meter.cached=11,
  '释放后仍有投递':r=>r.find(x=>x.data.fee==='released').data.count=1,
  '旧轮错账':r=>kind(r,'插话旧轮').ids.chargeId=first(r).ids.chargeId,
  '冷启未成功':r=>kind(r,'冷启动').exit=1,
  '已生成被当作采纳':r=>r.find(x=>x.data.resultState==='candidate').data.adopted=true
}
if(sample(file).some(r=>r.data.kind==='作者处置')) Object.assign(changes,{
  '漏处置':r=>r.splice(r.findIndex(x=>x.data.kind==='作者处置'),1),
  '处置冒用结果':r=>kind(r,'作者处置').ids.resultId=first(r).ids.resultId,
  '放弃却换版':r=>kind(r,'作者处置').to=2,
  '采纳又发请求':r=>r.find(x=>x.data.action==='采纳').data.after.posts++,
  '串用目标消息':r=>kind(r,'作者处置').ids.messageId=first(r).ids.messageId
})
exercise(file,false,changes)
if(long) exercise(long,true,{
  '长聊历史少一条':r=>r[3].data.preview.sequences.pop(),
  '必要项少一却允许':r=>kind(r,'拒绝').kind='预览',
  '主表漏末行':r=>r.pop(),
  '超容继续发送':r=>r.find(x=>x.data.stop===24).data.stop=0,
  '当末答转述为用户更正':r=>r.find(x=>x.data.echoTime).data.userTime=true,
  '试图补零':r=>first(r).amount=0,
  '流水串用':r=>r[4].data.ids.chargeId=first(r).ids.chargeId,
  '模拟缓存高报':r=>first(r).meter.cached++,
  '累计少算':r=>r[2].data.quotes-=0.001,
  '停后追加':r=>r.push(r[0])
})
