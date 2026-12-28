// 九州仙途 B2.1 的固定预期。两份轨迹各自检查，通过后才允许比较或导出。
import assert from 'node:assert/strict'
import { createHash } from 'node:crypto'

const terminal = d => d.kind === '终态' || d.kind === '插话旧轮'
const key = (scene, step) => scene + '/' + step
const guid = /^[a-f\d]{8}-(?:[a-f\d]{4}-){3}[a-f\d]{12}$/i
const bytes = text => Buffer.byteLength(text, 'utf8')

export function audit(rows, normalize, legacy) {
  const previews = new Map(), tasks = new Map(), decisions = new Map(), ids = new Set()
  let posts = 0, pending = 0, released = 0, settled = 0
  function unique(id) {
    assert.match(id, guid)
    assert(!ids.has(id), '重复标识')
    ids.add(id)
  }
  for (const [i, { version, scene, data: d }] of rows.entries()) {
    assert.equal(version, '九州仙途/B2.1')
    if (d.kind === '作者处置') {
      const t = tasks.get(d.ids.turnId)
      assert(t && t.scene === scene && t.resultState === 'candidate' && !decisions.has(d.ids.turnId))
      assert.equal(d.ids.taskId, t.ids.taskId)
      assert.equal(d.ids.resultId, t.ids.resultId)
      assert.equal(d.ids.messageId, tasks.get(t.original).ids.replyId)
      const adopt = t.attempt === 2
      assert.deepEqual([d.action, d.state, d.resultState, d.from, d.to],
        adopt ? ['采纳', 'applied', 'applied', 1, 2] : ['放弃', 'stopped', 'stale', 1, 1])
      assert.deepEqual(d.before, d.after)
      assert.deepEqual(d.before, { posts: adopt ? 7 : 5, calls: adopt ? 8 : 6, charges: adopt ? 7 : 5 })
      assert.equal(rows[i+1].data.kind, adopt ? '冷启动' : '预览')
      assert.equal(rows[i+1].data.point ?? rows[i+1].data.name, adopt ? '候选采纳及正常退出试聊清理' : '04 放弃后')
      decisions.set(d.ids.turnId, { ...d, line: i+1 })
      continue
    }
    if (d.kind === '冷启动') { assert.equal(d.exit, 0); continue }
    if (d.kind === '拒绝') continue
    const formal = terminal(d)
    const p = formal ? previews.get(key(scene, d.label)) : d
    assert(p, '未匹配预览')
    const view = p.preview ?? p.view
    const q = view.quote
    if (!formal) {
      unique(q.request.id)
      assert.equal(q.request.output, 512)
      assert.deepEqual([q.price.input, q.price.output, q.price.cache, q.price.accounting], [2, 6, null, 'CNY'])
      assert.equal(q.estimate, (q.request.input*2 + 3072)/1e6)
      if (d.kind === '预览') {
        unique(view.id)
        const k = key(scene, d.name)
        assert(!previews.has(k))
        previews.set(k, d)
        const msg = view.payload.messages
        assert.deepEqual(view.payload, d.expected)
        assert.equal(msg[0].role, 'system')
        assert.deepEqual(msg.at(-1), { role:'user', content:d.input })
        assert.deepEqual(msg.slice(1,-1), d.keep.map(h => ({ role:h.role, content:h.text })))
        assert.equal(q.request.input, 64 + bytes(msg[0].content) + bytes(d.input) +
          d.keep.reduce((n,h) => n + 16 + bytes(h.text), 0))
        assert.equal(d.excluded.length, view.omitted)
        continue
      }
      assert(['设置试聊','人物试聊'].includes(d.kind))
      if (d.kind === '人物试聊') {
        assert.equal(d.ids.feeId, q.request.id)
        assert.deepEqual(view.payload, d.post)
      }
      assert.equal(q.request.input, d.post.messages.reduce((n,m) => n + bytes(m.content), 0) +
        (d.kind === '设置试聊' ? 48 : 64 + 16*d.post.messages.length))
    } else {
      previews.delete(key(scene, d.label))
      assert.equal(d.input, p.input)
      assert.equal(d.ids.chargeId, q.request.id)
      unique(d.ids.taskId ?? d.ids.id)
      unique(d.ids.attemptId)
      unique(d.ids.resultId)
      if (d.kind === '终态') {
        unique(d.ids.turnId)
        unique(d.ids.operationId)
        assert.equal(d.ids.preview, view.id)
        assert.equal(d.adopted, d.resultState === 'applied')
        let original
        if (d.resultState === 'candidate') {
          const source = [...tasks.values()].find(t => t.scene === scene && t.ids.messageId === d.ids.messageId)
          assert(source?.adopted && d.state === 'waiting' && d.adopted === false)
          original = source.ids.turnId
        }
        tasks.set(d.ids.turnId, { ...d, scene, original })
      }
    }
    const state = d.fee ?? (formal ? 'settled' : d.state)
    if (state === 'released') {
      assert(d.count === 0 && d.amount === null && d.meter === null && d.post === null)
      released++
      continue
    }
    assert.equal(d.count, 1)
    assert(d.post && d.post.model === q.request.model && d.post.max_tokens === 512)
    if (formal) {
      assert.equal(d.address, view.address)
      assert.deepEqual(d.post, view.payload)
    }
    posts++
    if (state === 'pending') {
      assert(d.meter === null && d.amount === null)
      pending++
    } else {
      assert.equal(state, 'settled')
      assert.equal(d.amount, 0.000108)
      // 旧轮轨迹只导出了实付，没有单列 meter。
      if (d.kind !== '插话旧轮') {
        const m = d.meter ?? d.tokens
        assert.deepEqual([m.input, m.output, m.cached, m.manual], [36, 6, d.post.stream ? 10 : null, false])
        assert.equal(d.amount, (2*m.input + 6*m.output)/1e6)
      }
      settled++
    }
  }
  assert.deepEqual([previews.size, tasks.size, posts, settled, pending, released], [17, 186, 185, 183, 2, 6])
  assert.equal(decisions.size, legacy ? 0 : 2, '需要两条作者处置证据，历史 426 行仅可用 --legacy 查看')
  // 独立复核过的 B2.1 历史矩阵，固定每个仅预览位置、角色、版本、金额和顺序。
  // 排除新增的两行处置记录，它们通过上面的外键和状态单独核验。修改台本须重新评审核定。
  const source = rows.filter(r => r.data.kind !== '作者处置').map(r => JSON.stringify(r))
  assert.equal(source.length, 426)
  const digest = createHash('sha256').update(normalize(source).join('\n')+'\n').digest('hex')
  assert.equal(digest, '84182900e8d9677c580c07e312297e9d8d2ab1121da01a0e465d3336a2bfd0d0', 'B2.1 归一化内容与固定台本不符')
  return decisions
}
