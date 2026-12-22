import { computed, nextTick, ref, watch } from 'vue'
import { defineStore } from 'pinia'
import { api, changes, connect, connected, problem } from './service'
import { worlds } from './context'

type Draft = { text: string; scroll: number; caret: number }
type Tab = { world: string; branch: string; scroll: number }
function blank(): Tab { return { world: '', branch: '', scroll: 0 } }
const useWorkspace = defineStore('workspace', { state: () => ({
  active: 0, tabs: [0], views: Array.from({length:6},blank), drafts: {} as Record<string,Draft>,
  panel: false, width: 348, welcome: true
}) })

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

  async function write() {
    while (dirty) {
      dirty = false
      saveState.value = '保存中'
      try {
        const result = await api('workspace', { revision, state:ui.$state })
        revision = result.revision
        saveState.value = '草稿已保存'
      } catch {
        dirty = true
        saveState.value = '保存失败，重试'
        return false
      }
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
    if (dirty || pending || saved.revision < revision) return
    revision = saved.revision
    if (saved.state) {
      if (!saved.state.views.every((v: Tab) => worlds.some(w => w.id===v.world && w.branches.some(b => b.id===v.branch))))
        throw new Error('来源不可用')
      loaded.value = false
      ui.$patch(saved.state)
    }
    saveState.value = saved.state ? '草稿已保存' : '暂无更改'
    loaded.value = true
    await nextTick()
    restorePosition()
  }
  async function start() {
    await connect()
    if (connected.value) {
      try { await restore() }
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
  host.reloadWorkspace = () => { if (!dirty) void restore().catch(() => problem.value='恢复失败，请重试') }
  changes.onreconnected(() => host.reloadWorkspace?.())
  void start()
  return { ui, view, current, draft, flush, open, close, resize, editor, main, loaded, saveState }
}
