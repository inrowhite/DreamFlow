import { worlds } from './context.ts'

type Draft = { text: string; scroll: number; caret: number }
function blank() { return { world: '', branch: '', scroll: 0 } }
export function initial() {
  return { schema:1, active:0, tabs:[0], views:Array.from({length:6},blank),
    drafts:{} as Record<string,Draft>, panel:false, width:348, welcome:true }
}
function object(value:unknown): value is Record<string,unknown> {
  return !!value && typeof value==='object' && !Array.isArray(value)
}
function index(id:unknown): id is number {
  return typeof id==='number' && Number.isInteger(id) && id>=0 && id<6
}
function position(value:unknown) {
  return typeof value==='number' && Number.isSafeInteger(value) && value>=0 ? value : 0
}
function valid(world:unknown, branch:unknown) {
  return worlds.some(w => w.id===world && w.branches.some(b => b.id===branch))
}

export function normalize(input:unknown) {
  const state = initial()
  if (!object(input)) return {state, repaired:true}
  if (input.schema !== undefined && input.schema !== 1) throw new Error('工作区版本不兼容')
  let repaired = false
  if (index(input.active)) state.active=input.active
  else repaired=true
  const tabs = Array.isArray(input.tabs) ? input.tabs : []
  state.tabs = [...new Set(tabs.filter(index))]
  if (state.tabs.length!==tabs.length) repaired=true
  if (!state.tabs.includes(state.active)) { state.tabs.push(state.active); repaired=true }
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
