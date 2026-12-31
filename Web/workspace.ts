import { computed, nextTick, ref, watch } from 'vue'
import { defineStore } from 'pinia'
import { api, changes, connect, connected, problem } from './service'
import { legacy, type Choice, type World } from './context'

import { initial, normalize, reconcileWorlds, type Tab } from './layout'
const useWorkspace = defineStore('workspace', { state:initial })

export type EditCopy={branch:string;actor:string|null;viewer:string;kind:string;fields:Record<string,string>}
type EditState={seq:number;id:string;copy:EditCopy|null}
declare global {
  interface Window {
    noteEdit?:(source:object,copy:EditCopy|null)=>void
    editState?:EditState
  }
}

export function workspace() {
  const ui = useWorkspace()
  const catalog = ref<World[]>([])
  const catalogError = ref('')
  const listing = ref(false)
  let query = 0
  async function refresh() {
    const id = ++query
    listing.value = true
    try {
      const result:World[] = await api('worlds')
      if (id===query) { catalog.value=result; catalogError.value='' }
    } catch {
      if (id===query) catalogError.value='世界列表加载失败，已保留原有标签和草稿。'
    } finally { if(id===query) listing.value=false }
  }
  const module = computed(() => typeof ui.active==='number' ? ui.active : 0)
  watch(module, (next, previous) => {
    if (next===0 && (previous===1 || previous===5 || previous===3)) void refresh()
    if(next===3) ui.panel=false
  })
  const view = computed(() => typeof ui.active==='number' ? ui.views[ui.active] : ui.objects[ui.active])
  const worlds = computed<Choice[]>(() => [
    legacy[0],
    ...catalog.value.filter(w=>!w.archived || w.id===view.value.world).map(w=>({
      id:w.id,name:w.settings.name+(w.archived?'（已归档）':''),
      branches:[{id:'',name:'世界概览'},...w.branches.map(b=>({id:b.id,name:b.name+' · '+(b.purpose==='life'?'生活':'创作')}))]
    })),
    ...legacy.slice(1).filter(w=>ui.views.some(v=>v.world===w.id) || Object.keys(ui.drafts).some(k=>k.split('/')[1]===w.id))
  ])
  const current = computed(() => worlds.value.find(w => w.id === view.value.world) ??
    {id:view.value.world,name:'来源暂不可用',branches:[]})
  const key = computed(() => [module.value, view.value.world, view.value.branch].join('/'))
  const draft = computed(() => ui.drafts[key.value] ??= { text:'', scroll:0, caret:0 })
  const saveState = ref('正在恢复')
  const loaded = ref(false)
  watch([catalog,loaded],()=>{
    if(loaded.value && query && !listing.value && !catalogError.value)
      reconcileWorlds(ui,new Set(catalog.value.map(w=>w.id)))
  })
  changes.on('archive',refresh)
  const editor = ref<HTMLTextAreaElement>()
  const main = ref<HTMLElement>()
  let revision = 0, dirty = false, pending: Promise<boolean> | undefined
  let timer = 0
  const bridge = (window as any).chrome?.webview
  // 每个编辑面板只清理自己当前的副本。退出时宿主还能同步取回最后一笔，防止消息尚在队列中。
  let owner:object|undefined,seq=0
  window.noteEdit=(source,copy)=>{
    if(!copy && owner!==source)return
    const old=window.editState
    const id=old && owner===source?old.id:crypto.randomUUID()
    owner=copy?source:undefined
    window.editState={seq:++seq,id,copy}
    bridge?.postMessage('edit:'+JSON.stringify(window.editState))
  }
  const edits: Record<string,string> = {}
  function recordInput(value:string) {
    edits[key.value] = value
    saveState.value='随手记正在保存'
    bridge?.postMessage(edits)
  }
  const copies = ref<{id:string;time:string;texts:Record<string,string>;kind:string|null;draftId:string|null;newer:boolean}[]>([])
  async function discard(id:string,creation=false) {
    try {
      await api((creation?'creation/':'')+'recovery/'+id+'/discard', {})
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
      if(Object.keys(edits).length)saveState.value='随手记正在保存'
      try {
        const result = await api('workspace', attempt)
        if (result.revision !== attempt.revision + 1) throw new Error()
      } catch {
        const saved = await api('workspace').catch(() => null)
        if (!saved || saved.revision !== attempt.revision + 1 || saved.operationId !== attempt.operationId) {
          clearTimeout(timer)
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
        saveState.value = '随手记草稿已保存'
      }
      if(!dirty && !saveState.value.startsWith('随手记'))saveState.value='工作区已记住位置'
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
    if(saveState.value.includes('失败'))return
    if(!Object.keys(edits).length)saveState.value='正在记录工作区'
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
    if (dirty || attempt || pending || saved.revision < revision || (loaded.value && saved.revision===revision)) return
    revision = saved.revision
    if (saved.state !== null || saved.invalid) {
      const { state, repaired } = normalize(saved.state)
      preserveOriginal = repaired || saved.invalid || saved.state?.schema!==2
      if (repaired || saved.invalid) problem.value='部分工作区数据无法读取，已恢复可用草稿。原始记录将保留在本机数据库。'
      loaded.value = false
      ui.$state = state
    }
    saveState.value = saved.state ? '工作区已恢复' : '暂无更改'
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
        await Promise.all([restore(), refresh()])
        if (loaded.value) bridge?.postMessage('ready')
      }
      catch { problem.value = '无法恢复工作区或来源已失效。原草稿已保留，请检查资料版本。' }
    }
  }
  function open(id:Tab, branch?:string) {
    if (typeof id==='string') {
      if (!ui.objects[id]) ui.objects[id]={world:id,branch:'',scroll:0}
      if (branch!==undefined) ui.objects[id].branch=branch
      ui.recent=[id,...ui.recent.filter(x=>x!==id)].slice(0,50)
    }
    if (!ui.tabs.includes(id)) ui.tabs.push(id)
    ui.active = id
  }
  function browse(id:string) {
    if (module.value===0 && catalog.value.some(w=>w.id===id)) { open(id); return }
    if (typeof ui.active==='string') open(0)
    view.value.world=id
    view.value.branch=current.value.branches[0]?.id ?? ''
  }
  function close(id:Tab) {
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
  let saving=0
  host.saveWorkspace = () => {
    const operation=++saving
    host.saveResult = 'pending'
    Promise.all([flush(),window.flushCreation?.()??true,window.flushChat?.()??true]).then(results=>{
      if(operation===saving)host.saveResult=!results.every(Boolean)?'error':host.editState?.copy?'draft':'ok'
    }).catch(()=>{if(operation===saving)host.saveResult='error'})
  }
  host.reloadWorkspace = () => { void refresh(); if (attempt || dirty) void flush(); else void restore().catch(() => problem.value='恢复失败，请重试') }
  watch(connected, value => { if (value && loaded.value) host.reloadWorkspace?.() })
  void start()
  return { copies, discard, recordInput, ui, module, view, current, worlds, catalog, refresh, listing, catalogError,
    browse, draft, flush, open, close, resize, editor, main, loaded, saveState, start }
}
