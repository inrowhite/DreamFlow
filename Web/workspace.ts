import { computed, nextTick, ref, watch } from 'vue'
import { defineStore } from 'pinia'
import { api, changes, connect, connected, problem } from './service'
import { worlds } from './context'

import { initial, normalize } from './layout'
const useWorkspace = defineStore('workspace', { state:initial })

export function workspace() {
  const ui = useWorkspace()
  const view = computed(() => ui.views[ui.active])
  const current = computed(() => worlds.find(w => w.id === view.value.world)!)
  const key = computed(() => [ui.active, view.value.world, view.value.branch].join('/'))
  const draft = computed(() => ui.drafts[key.value] ??= { text:'', scroll:0, caret:0 })
  const saveState = ref('正在恢复')
  const loaded = ref(false)
  const editor = ref<HTMLTextAreaElement>()
  const main = ref<HTMLElement>()
  let revision = 0, dirty = false, pending: Promise<boolean> | undefined
  let timer = 0
  const bridge = (window as any).chrome?.webview
  const edits: Record<string,string> = {}
  function recordInput(value:string) {
    edits[key.value] = value
    bridge?.postMessage(edits)
  }
  const copies = ref<{id:string;time:string;texts:Record<string,string>}[]>([])
  async function discard(id:string) {
    try {
      await api('recovery/'+id+'/discard', {})
      copies.value = copies.value.filter(c=>c.id!==id)
    } catch { problem.value='未能移除恢复副本，请重试。' }
  }

  let preserveOriginal=false
  let attempt: { preserveOriginal:boolean; revision:number; operationId:string; state:unknown } | undefined
  async function write() {
    while (dirty || attempt) {
      if (!attempt) {
        dirty = false
        attempt = { preserveOriginal, revision, operationId:crypto.randomUUID(), state:JSON.parse(JSON.stringify(ui.$state)) }
      }
      saveState.value = '保存中'
      try {
        const result = await api('workspace', attempt)
        if (result.revision !== attempt.revision + 1) throw new Error()
      } catch {
        const saved = await api('workspace').catch(() => null)
        if (!saved || saved.revision !== attempt.revision + 1 || saved.operationId !== attempt.operationId) {
          saveState.value = saved && saved.revision !== attempt.revision
            ? '保存失败，版本冲突，请保留草稿' : '保存失败，重试'
          return false
        }
      }
      revision = attempt.revision + 1
      preserveOriginal=false
      attempt = undefined
      if (!dirty && Object.keys(edits).length) {
        for (const id of Object.keys(edits)) delete edits[id]
        bridge?.postMessage(null)
      }
      saveState.value = '草稿已保存'
    }
    return true
  }
  function flush(): Promise<boolean> {
    clearTimeout(timer)
    return pending ??= write().finally(() => { pending = undefined })
  }
  watch(ui.$state, () => {
    if (!loaded.value) return
    dirty = true
    saveState.value = '保存中'
    clearTimeout(timer)
    timer = window.setTimeout(flush, 350)
  }, { deep:true, flush:'sync' })

  function restorePosition() {
    if (main.value) main.value.scrollTop = view.value.scroll
    if (editor.value) {
      const d = draft.value
      editor.value.setSelectionRange(d.caret,d.caret)
      editor.value.scrollTop = d.scroll
    }
    document.querySelector('.tabs .selected')?.scrollIntoView({block:'nearest',inline:'nearest'})
  }
  watch([key, () => ui.panel, loaded], restorePosition, {flush:'post'})

  async function restore() {
    const saved = await api('workspace')
    if (dirty || attempt || pending || saved.revision < revision) return
    revision = saved.revision
    if (saved.state !== null || saved.invalid) {
      const { state, repaired } = normalize(saved.state)
      preserveOriginal = repaired || saved.invalid
      if (preserveOriginal) problem.value='部分工作区数据无法读取，已恢复可用草稿。原始记录将保留在本机数据库。'
      loaded.value = false
      ui.$state = state
    }
    saveState.value = saved.state ? '草稿已保存' : '暂无更改'
    loaded.value = true
    await nextTick()
    restorePosition()
  }
  async function start() {
    await connect()
    if (connected.value) {
      copies.value = await api('recovery').catch(() => {
        problem.value = '无法读取本机恢复副本，请检查目录权限。'
        return []
      })
      try {
        await restore()
        if (loaded.value) bridge?.postMessage('ready')
      }
      catch { problem.value = '无法恢复工作区或来源已失效。原草稿已保留，请检查资料版本。' }
    }
  }
  function open(id:number) {
    if (!ui.tabs.includes(id)) ui.tabs.push(id)
    ui.active = id
  }
  function close(id:number) {
    const at = ui.tabs.indexOf(id)
    ui.tabs.splice(at,1)
    if (!ui.tabs.length) ui.tabs.push(0)
    if (ui.active===id) ui.active = ui.tabs[Math.min(at,ui.tabs.length-1)]
  }
  function resize(event:PointerEvent) {
    const handle = event.currentTarget as HTMLElement
    handle.setPointerCapture(event.pointerId)
    handle.onpointermove = e => { if (handle.hasPointerCapture(e.pointerId))
      ui.width = Math.min(540,window.innerWidth-450,Math.max(320,window.innerWidth-e.clientX)) }
  }

  const host = window as Window & { saveResult?: string; saveWorkspace?: () => void; reloadWorkspace?: () => void }
  host.saveWorkspace = () => {
    host.saveResult = 'pending'
    flush().then(ok => host.saveResult = ok ? 'ok' : 'error')
  }
  host.reloadWorkspace = () => { if (attempt || dirty) void flush(); else void restore().catch(() => problem.value='恢复失败，请重试') }
  changes.onreconnected(() => host.reloadWorkspace?.())
  void start()
  return { copies, discard, recordInput, ui, view, current, draft, flush, open, close, resize, editor, main, loaded, saveState }
}
