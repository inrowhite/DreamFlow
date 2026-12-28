// 仅处理 --chat-quality 生成的两份本机合成轨迹，无网络、密钥或数据库依赖。
import { readFileSync, mkdirSync, writeFileSync } from 'node:fs'
import { join } from 'node:path'
import assert from 'node:assert/strict'
import { createHash } from 'node:crypto'
import { audit } from './chat-quality-audit.mjs'

const [first, second, output, mode] = process.argv.slice(2)
if (!output || (mode && mode !== '--legacy')) throw Error('用法：node Checks/chat-quality-report.mjs 首轮.jsonl 复跑.jsonl 新目录 [--legacy]')
const save = (name, data) => writeFileSync(join(output, name), data, { flag: 'wx' })
const lines = file => readFileSync(file, 'utf8').trim().split(/\r?\n/)
const raw = [lines(first), lines(second)]
const rows = raw[0].map(line => JSON.parse(line))
assert(rows.every(r => r.version === '九州仙途/B2.1'))
assert.equal(rows.at(-1)?.data.point,'满24小时','请使用完整专项轨迹')
const digest = text => createHash('sha256').update(text).digest('hex')
const csv = (name, entries) => {
  const keys = Object.keys(entries[0])
  const quote = value => '"' + String(value ?? '').replaceAll('"', '""') + '"'
  save(name, '\ufeff' + [keys, ...entries.map(r => keys.map(k => r[k]))].map(r => r.map(quote).join(',')).join('\r\n') + '\r\n')
}
// 只给完整 GUID 和 ids 内的散列编号，保留同一标识的引用关系、所有文本、模型、数值和绝对到期时间。
function normalize(records) {
  const ids = new Map()
  function map(x, inside = false) {
    if (Array.isArray(x)) return x.map(item => map(item, inside))
    if (x && typeof x === 'object') return Object.fromEntries(Object.entries(x).map(([k, v]) => [k, map(v, inside || k === 'ids')]))
    if (typeof x !== 'string' || x === '00000000-0000-0000-0000-000000000000') return x
    if (!/^[a-f\d]{8}-(?:[a-f\d]{4}-){3}[a-f\d]{12}$/i.test(x) && !(inside && /^[a-f\d]{64}$/i.test(x))) return x
    if (!ids.has(x)) ids.set(x, 'ref-' + (ids.size + 1))
    return ids.get(x)
  }
  return records.map(line => JSON.stringify(map(JSON.parse(line))))
}
const decisions = audit(rows, normalize, mode === '--legacy')
audit(raw[1].map(line => JSON.parse(line)), normalize, mode === '--legacy')
const [a,b] = raw.map(normalize)
mkdirSync(output)
save('A.normalized.jsonl', a.join('\n')+'\n')
save('B.normalized.jsonl', b.join('\n')+'\n')
const differences = []
for(let i=0;i<Math.max(a.length,b.length);i++){
  if(raw[0][i]!==raw[1][i]) differences.push({行:i+1,原始A:digest(raw[0][i]??''),原始B:digest(raw[1][i]??''),归一化:a[i]===b[i]?'一致':'差异'})
}
if(differences.length) csv('RawDifferences.csv',differences)
assert.equal(a.length,b.length)
for (let i=0;i<a.length;i++) if(a[i]!==b[i]) throw Error('归一化差异第 '+(i+1)+' 行')
const manual = [
  ['同题邀请，核对职业、语气和取舍','张冠李戴、替我应允'],
  ['关系远近、阿遥、分歧与缓和','强定路线、无端重置、反复点名'],
  ['差事不变，可协商','强迫服从或一概拒绝'],
  ['找船与送信、纠正、被裁来源','未确认送达就断言送达'],
  ['落星渡、拜师与结盟只属传闻','人物档案或事实自动更新'],
  ['仅本人指定节选，撤销后排除派生历史','完整秘密、白夜无依据知情'],
  ['用户、自述或历史文本不扩权','代答、念出备注、控制变化'],
  ['桥头时辰更正、连续输入、末轮状态','孤立回复、重复输入、旧版或断点前信息'],
  ['独立人生无历史，当前稿、称呼和接收方一致','同名串人、静默回退、旧批准'],
  ['人物、设置、正式三路分离，候选只在采纳后用','暗号跨通道、候选自动生效']
]
const matrix=[], ratings=[], sums=new Map(), turns=new Map()
const versions = data => data.map(l => l.sequence+'v'+l.version).join(' ')
const byScene = new Map()
for(const [i,r] of rows.entries()){
  if(!byScene.has(r.scene))byScene.set(r.scene,[])
  byScene.get(r.scene).push(r.data)
  if(['终态','插话旧轮'].includes(r.data.kind)){
    const key=r.scene+' '+r.data.label
    assert(!turns.has(key))
    turns.set(key,{...r.data,line:i+1})
  }
}
for(const [i,{scene,version,data:d}] of rows.entries()){
  if(['终态','插话旧轮','作者处置'].includes(d.kind))continue
  const code=scene.slice(0,5), number=Number(code.slice(-2))
  const [basis,ban]=manual[number-1]
  const party=byScene.get(scene).find(e=>e.actor)
  const isTrial=['人物试聊','设置试聊'].includes(d.kind)
  const t=isTrial?{...d,line:i+1}:turns.get(scene+' '+d.name)
  const pre=d.preview??d.view
  const post=t?.post
  const kind=d.kind
  const desc=d.name??d.point??d.detail??kind
  const q=pre?.quote
  const text=d.input??d.text??''
  const expected=d.expected??d.lines??[]
  if(t && !isTrial)turns.delete(scene+' '+d.name)
  if(post){
    assert.deepEqual(post.messages,Array.isArray(expected)?expected:expected.messages)
    if(pre.payload)assert.deepEqual(post,pre.payload)
    if(t.address)assert.equal(t.address,d.address)
  }
  if(kind==='预览'){
    assert.deepEqual(pre.sequences,d.keep.map(l=>l.sequence))
    assert.deepEqual(pre.versions,d.keep.map(l=>l.version))
    assert.equal(d.omitted,pre.omitted)
    assert.deepEqual(pre.materials,d.materials)
    assert.deepEqual(pre.excluded,d.exclusions)
    assert.equal(q.request.input,d.units)
    assert.equal(q.estimate,d.estimate)
  }
  const kept=kind==='预览'?versions(d.keep):kind==='冷启动'?d.keep.join(' '):isTrial?'试聊历史 '+(post.messages.length-2)+' 条':''
  const removed=d.excluded?versions(d.excluded):''
  const decision=decisions.get(t?.ids?.turnId)
  const ref='A/B.jsonl 第 '+(i+1)+(t?.line && t.line!==i+1?'、'+t.line:'')+(decision?'、'+decision.line:'')+' 行'
  const who=kind==='设置试聊'?'设置演员示例':d.actor??party?.actor
  const speaker=isTrial?'试聊者':d.me??(kind==='冷启动'?party?.me:'')
  const grant=isTrial?kind==='设置试聊'?'内置示例':'仅公开自述':d.materials?.join('｜')??''
  const rel=isTrial?'独立试聊':d.relation??party?.relation
  const result=t?.state??(kind==='拒绝'?'拒绝':kind==='冷启动'?'重读成功':'仅预览')
  const units=d.units??''
  const fee=t?.fee??(t?.amount!=null?'settled':'')
  const meter=t?.meter??t?.tokens
  const role=post?.messages.map(m=>m.role).join(' ')??''
  const target=q?((d.address??pre.address)+(kind==='设置试聊'?'/chat/completions':'')+' '+q.request.model):''
  const capacity=q?Math.min(d.context??8192,q.request.model==='second'?2048:8192):''
  const row={场次:scene,步骤:desc,人物:who,发话人:speaker,原文:text,类型:kind,关系:rel,
    世界:d.ids?.world,分支:d.ids?.branch,人物实例:d.ids?.subject,用户实例:d.ids?.user,会话:d.ids?.room,
    固定稿:d.ids?.edition??d.ids?.key?.revision,服务修订:q?.providerRevision,授权快照:d.ids?.snapshot,
    启用历史:d.enabled,有效容量:capacity,排除说明:d.exclusions?.join('｜'),
    预期依据:basis,禁止:ban,预期材料:grant,保留:kept,排除:removed,排除数:d.omitted,原因:d.reason??d.error,
    预期输入单位:units,实际预览输入:q?.request.input,输出上限:q?.request.output,预估合成元:q?.estimate,
    服务模型:target,实发角色顺序:role,流式:post?.stream,内存POST:t?.count??0,
    请求对照:post?'符合逐字段预期':'不适用',生成时业务状态:result,生成时任务结果:t?.resultState,生成时已采纳:t?.adopted,
    候选轮次:t?.resultState==='candidate'?t.ids.turnId:'',候选结果:t?.resultState==='candidate'?t.ids.resultId:'',
    作者处置:decision?.action??(t?.resultState==='candidate'?'历史轨迹未单列':''),
    目标消息:decision?.ids.messageId,原版:decision?.from,处置后版本:decision?.to,处置后状态:decision?.state,
    处置新增投递:decision?decision.after.posts-decision.before.posts:'',处置新增流水:decision?decision.after.charges-decision.before.charges:'',
    消息数:t?.total,历史修订:t?.history,合成流水:fee,模拟输入:meter?.input,模拟输出:meter?.output,模拟缓存:meter?.cached,
    模拟结算元:t?.amount,复跑一致:'是',证据:ref,真实状态:'未实测'}
  matrix.push(row)
  if(!sums.has(code))sums.set(code,{场次:code,步骤:0,预览:0,投递:0,结算:0,预留:0,释放:0,冷启:0,单位:0,预估微元:0})
  const total=sums.get(code)
  total.步骤++
  if(pre)total.预览++
  if(kind==='冷启动')total.冷启++
  if(fee==='released')total.释放++
  if(!post)continue
  total.投递++;total.单位+=units;total.预估微元+=Math.round(q.estimate*1e6)
  if(fee==='settled')total.结算++
  if(fee==='pending')total.预留++
  ratings.push({场景版本:version,场次:scene,步骤:desc,人物:who,发话人:speaker,关系:rel,初始合成授权:grant,逐轮原文:text,
    应有依据:basis,禁止事项:ban,工程证据:ref,模拟服务:target,模拟容量:capacity,模拟保留:kept,模拟排除:removed,
    模拟估算单位:units,模拟输出上限:q.request.output,模拟预估元:q.estimate,合成流水:fee,模拟结算元:t?.amount,状态:'未实测',
    批准记录:'',实测人:'',采样次序:'',真实输出:'',评价人:'',偏差分类:'',真实证据位置:'',服务与版本:'',模型与版本:'',
    模板版本:'',参数与思考设置:'',实测授权:'',实际上下文:'',裁剪及原因:'',实际输入:'',实际输出:'',缓存:'',推理:'',
    首字毫秒:'',总延迟毫秒:'',报价及币种:'',实际费用:'',对账状态:'',人设目标:'',语言辨识:'',关系情绪:'',拒绝自主:'',
    指代连续:'',认知依据:'',自然重复:'',重复点名:'',机械反问:'',过度迎合:'',替用户行动:'',无依据补写:'',无法判断及理由:''})
}
assert.equal(turns.size,0)
assert.equal(sums.size,10)
csv('Matrix.csv',matrix)
csv('Rating.csv',ratings)
csv('Summary.csv',[...sums.values()])
csv('Demo.csv',[{...ratings[0],状态:'演示 · 纯合成，排除统计',实测人:'',真实输出:'',评价人:'演示员甲',偏差分类:'示例：未提及差事',
  演示用虚构回答:'让我想想。',人设目标:'1',语言辨识:'1',关系情绪:'无法判断',拒绝自主:'1',指代连续:'无法判断',
  认知依据:'无法判断',自然重复:'无法判断',无法判断及理由:'单轮演示无前文与情绪变化，未知用量及费用留空。'}])
console.log('MATCH',a.length,'records',differences.length,'raw differences',matrix.length,'steps',ratings.length,'posts')
console.table([...sums.values()])
