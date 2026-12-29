import { legacy } from './context.ts'

type Draft = { text: string; scroll: number; caret: number }
export type Tab = number|string
export type View = {world:string;branch:string;scroll:number}
export type WorldDraft = {cover?:{id:string|null};operationId:string;action:string;worldId?:string;revision?:string;peopleRevision?:string;name:string;
  background:string;rules:string;isMain:boolean;isSpace:boolean;purpose:string;branchId?:string;
  sources:string[];includeBranches:boolean}
const stable = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/
function blank() { return { world: '', branch: '', scroll: 0 } }
// 只在完整读取世界目录后整理失效的位置。非空随手记和未完成的编辑仍按原标识保留。
export function reconcileWorlds(ui:ReturnType<typeof initial>,ids:Set<string>){
  const retained=new Set(Object.keys(ui.drafts).filter(k=>ui.drafts[k].text).map(k=>k.split('/')[1]))
  if(ui.worldDraft?.worldId)retained.add(ui.worldDraft.worldId)
  const missing=(id:string)=>stable.test(id) && !ids.has(id) && !retained.has(id)
  if(typeof ui.active==='string' && missing(ui.active)){
    if(!ui.tabs.includes(0))ui.tabs.push(0)
    ui.active=0
  }
  if(ui.tabs.some(id=>typeof id==='string' && missing(id)))
    ui.tabs=ui.tabs.filter(id=>typeof id!=='string' || !missing(id))
  if(ui.recent.some(missing))ui.recent=ui.recent.filter(id=>!missing(id))
  for(const id of Object.keys(ui.objects))if(missing(id))delete ui.objects[id]
  for(const view of ui.views)if(missing(view.world))Object.assign(view,blank())
  for(const key of Object.keys(ui.drafts))if(missing(key.split('/')[1]))delete ui.drafts[key]
}
export function initial() {
  return { schema:2, active:0 as Tab, tabs:[0] as Tab[], views:Array.from({length:6},blank),
    objects:{} as Record<string,View>, recent:[] as string[],
    worldDraft:null as WorldDraft|null,
    drafts:{} as Record<string,Draft>, panel:false, width:348, welcome:true }
}
function object(value:unknown): value is Record<string,unknown> {
  return !!value && typeof value==='object' && !Array.isArray(value)
}
function index(id:unknown): id is Tab {
  return typeof id==='string' ? stable.test(id) : typeof id==='number' && Number.isInteger(id) && id>=0 && id<6
}
function position(value:unknown) {
  return typeof value==='number' && Number.isSafeInteger(value) && value>=0 ? value : 0
}
function valid(world:unknown, branch:unknown) {
  // 目录可能暂时离线。验证标识格式，实际归属在读取目录后核对。
  return (typeof world==='string' && stable.test(world) &&
    typeof branch==='string' && (branch==='' || stable.test(branch))) ||
    legacy.some(w => w.id===world && w.branches.some(b => b.id===branch))
}

export function normalize(input:unknown) {
  const state = initial()
  if (!object(input)) return {state, repaired:true}
  if (input.schema !== undefined && input.schema !== 1 && input.schema !== 2) throw new Error('工作区版本不兼容')
  let repaired = false
  const f=input.worldDraft
  if (f!=null) {
    if (object(f) && (f.cover===undefined || object(f.cover) && (f.cover.id===null || typeof f.cover.id==='string' && stable.test(f.cover.id)))
      && typeof f.action==='string' && ['create','copy','edit','branch','clone'].includes(f.action)
      && typeof f.operationId==='string' && stable.test(f.operationId)
      && ['worldId','revision','peopleRevision','branchId'].every(k=>f[k]===undefined || typeof f[k]==='string' && stable.test(f[k]))
      && typeof f.name==='string' && typeof f.background==='string' && typeof f.rules==='string'
      && typeof f.isMain==='boolean' && typeof f.isSpace==='boolean' && typeof f.includeBranches==='boolean'
      && typeof f.purpose==='string' && Array.isArray(f.sources) && f.sources.every(s=>typeof s==='string' && stable.test(s)))
      state.worldDraft=f as WorldDraft
    else repaired=true
  }
  if (index(input.active)) state.active=input.active
  else repaired=true
  const tabs = Array.isArray(input.tabs) ? input.tabs : []
  state.tabs = [...new Set(tabs.filter(index))]
  if (state.tabs.length!==tabs.length) repaired=true
  if (!state.tabs.includes(state.active)) { state.tabs.push(state.active); repaired=true }
  if (Array.isArray(input.recent)) state.recent=input.recent.filter((id):id is string=>
    typeof id==='string' && stable.test(id)).slice(0,50)
  if (object(input.objects)) for (const [id,v] of Object.entries(input.objects)) {
    if (stable.test(id) && object(v) && v.world===id && typeof v.branch==='string' && valid(id,v.branch))
      state.objects[id]={world:id,branch:v.branch,scroll:position(v.scroll)}
    else repaired=true
  }
  for (const id of state.tabs) if (typeof id==='string' && !state.objects[id]) {
    state.objects[id]={world:id,branch:'',scroll:0}
    repaired=true
  }
  if (typeof input.panel==='boolean') state.panel=input.panel
  if (typeof input.welcome==='boolean') state.welcome=input.welcome
  if (typeof input.width==='number' && Number.isFinite(input.width))
    state.width=Math.max(320,Math.min(540,Math.round(input.width)))
  if (state.width!==input.width) repaired=true
  const views=Array.isArray(input.views) ? input.views : []
  if (views.length!==state.views.length) repaired=true
  state.views.forEach((_,i)=>{
    const v=views[i]
    if (object(v) && typeof v.world==='string' && typeof v.branch==='string' && valid(v.world,v.branch))
      state.views[i]={world:v.world,branch:v.branch,scroll:position(v.scroll)}
    else repaired=true
  })
  if (!object(input.drafts)) repaired=true
  else for (const [key,value] of Object.entries(input.drafts)) {
    const [id,world,branch,...extra]=key.split('/')
    if (!/^[0-5]$/.test(id) || extra.length || !valid(world,branch) || !object(value) || typeof value.text!=='string') {
      repaired=true
      continue
    }
    state.drafts[key]={text:value.text,scroll:position(value.scroll),caret:Math.min(value.text.length,position(value.caret))}
  }
  return {state,repaired}
}
