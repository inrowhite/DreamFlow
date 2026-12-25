import {reactive} from 'vue'
import {api} from './service'
import type {Draft} from './chat'
import type {Local} from './chatSend'

declare global { interface Window {flushChat?:()=>Promise<boolean>} }
export const session=crypto.randomUUID()
const records=new Map<string,Local>()
const writes=new Map<string,Promise<boolean>>()
const draftKey=(row:Draft)=>row.conversationId+(row.mode==='online'?'/online':'')
export function restoreDraft(row:Draft){
  const old=records.get(draftKey(row))
  if(old && (old.dirty || old.busy || old.sending || old.held || old.revision>=row.revision))return old
  const state=reactive<Local>({...row,dirty:false,error:'',busy:false})
  records.set(draftKey(row),state)
  return state
}

// 恢复副本中的原操作仅用于核对。准备写入及等待费用确认阶段尚未发送。
export function journal(d:Local){
  const bridge=(window as any).chrome?.webview
  const pending=d.sending && !d.preparing && !d.cost?JSON.stringify(d.sending):''
  const held=d.held || (!pending && d.sending?.text) || ''
  const copy=pending || held || d.dirty && d.text?{session,mode:d.mode??'demo',text:d.text,caret:String(d.caret),pending,held}:null
  bridge?.postMessage('chat:'+d.conversationId+JSON.stringify(copy))
}

// 每个会话最多一笔草稿写入在途。仅确认发送时的快照，后续键入继续排队。
export function save(d:Local):Promise<boolean>{
  const id=draftKey(d)
  if(writes.has(id))return writes.get(id)!
  if(!d.dirty || d.sending)return Promise.resolve(true)
  async function drain(){
    try{
      while(d.dirty && !d.sending){
        const edit=d.attempt??={operationId:crypto.randomUUID(),conversationId:d.conversationId,mode:d.mode,revision:d.revision,text:d.text,caret:d.caret}
        const ack:Draft=await api('chat/input',edit)
        if(ack.revision!==edit.revision+1 || ack.text!==edit.text)throw new Error()
        d.attempt=undefined
        d.revision=ack.revision
        d.dirty=d.text!==edit.text || d.caret!==edit.caret
        d.error=''
        if(!d.dirty)journal(d)
      }
      return true
    }catch{
      d.error='草稿尚未确认，请重试或复制保留。'
      return false
    }finally{writes.delete(id)}
  }
  const pending=drain()
  writes.set(id,pending)
  return pending
}
let position=Promise.resolve(true)
export function savedPosition(){return position}
export function remember(conversationId:string,anchor:number,alignEnd:boolean){
  position=position.then(()=>api('chat/position',{conversationId,anchor,alignEnd})).catch(()=>false)
  return position
}
export async function flushDrafts(){
  const result=await Promise.all([position,...[...records.values()].map(save)])
  return result.every(Boolean)
}
window.flushChat=flushDrafts
