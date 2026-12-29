import type {Draft,Progress,Send} from './chat'

type Edit=Pick<Draft,'mode'|'conversationId'|'text'|'caret'|'revision'> & {operationId:string}
export type Local=Draft & {
  dirty:boolean;error:string;attempt?:Edit;busy:boolean
  sending?:Send;preparing?:boolean;checked?:boolean;cost?:string;held?:string;notice?:string
}
type Post=(path:string,body:Send|{preview:string;budget:string;estimate:number})=>Promise<any>
type Storage={save:(d:Local)=>Promise<boolean>;journal:(d:Local)=>void}
type Intent='withdraw'|'send'|'check'|'resend'|'confirm'|Progress
type Outcome={state:'committed'|'unknown'|'unavailable'} | {state:'rejected';reason:string} |
  {state:'approval';estimate:number;currency:string;budget:string}

const guid=(id:unknown)=>typeof id==='string' && /^[\da-f]{8}-(?:[\da-f]{4}-){3}[\da-f]{12}$/i.test(id) &&
  id!=='00000000-0000-0000-0000-000000000000'

// 只读核对与执行发送始终走不同端点。无记录时仍可能有在途事务。
export async function checkSend(post:Post,cmd:Send):Promise<Outcome>{
  try{
    if(cmd.mode==='group'){
      const result=await post('groups/status',cmd)
      if(result.state==='committed' && result.id===cmd.messageId && guid(result.id))return {state:'committed'}
      return {state:result.state==='unknown'?'unknown':'unavailable'}
    }
    const result=await post('chat/status',cmd)
    if(result.state==='committed' && guid(result.turnId))return {state:'committed'}
    if(result.state==='rejected' && result.turnId==null)return {state:'rejected',reason:'原操作与已保存的记录不一致。'}
    if(result.state==='unknown' && result.turnId==null)return {state:'unknown'}
  }catch{ /* 未取得完整核对结果 */ }
  return {state:'unavailable'}
}

async function execute(post:Post,cmd:Send):Promise<Outcome>{
  try{
    if(cmd.mode==='group'){
      const result=await post('groups/send',cmd)
      return {state:result.id===cmd.messageId && guid(result.id)?'committed':'unavailable'}
    }
    const result=await post('chat/send',cmd)
    if(guid(result.turnId) && result.estimate==null && result.budget==null && result.currency==null)
      return {state:'committed'}
    if(result.turnId===null && Number.isFinite(result.estimate) && result.estimate>=0 &&
      guid(result.budget) && typeof result.currency==='string' && result.currency.trim())
      return {state:'approval',estimate:result.estimate,currency:result.currency,budget:result.budget}
  }catch(error){
    const e=error as {status?:number;code?:string;message?:string}|null
    if(e?.status===400 && e.code==='chat_rejected' && typeof e.message==='string' && e.message)
      return {state:'rejected',reason:e.message}
  }
  return {state:'unavailable'}
}

function restoreText(d:Local,cmd:Send){
  if(cmd.retry || cmd.rewrite)return
  if(d.text)d.held=cmd.text
  else{
    d.text=cmd.text
    d.caret=cmd.text.length
    d.dirty=true
  }
}

export function cancelCost(d:Local,storage:Storage){
  if(!d.cost || !d.sending || d.busy)return
  restoreText(d,d.sending)
  d.cost=d.sending=undefined
  storage.journal(d)
  void storage.save(d)
}

// 发送快照与下一条输入分离。旧草稿写入结束后才固定命令中的修订号。
// 未确认前，下一条输入只写恢复副本，避免与发送事务争用同一草稿修订。
export async function submit(d:Local,intent:Intent,post:Post,storage:Storage,preview?:string,stamp?:string){
  if(d.busy || d.held)return false
  if(d.mode==='online' && (!d.sending && (!preview || d.dirty) || intent==='resend'))return false
  let cmd=d.sending
  if(cmd){
    if(d.cost ? intent!=='confirm' : intent!=='check' && !(d.checked &&
      (intent==='resend' || intent==='withdraw' && cmd.mode==='online')))return false
  }else if(typeof intent==='string' && (intent!=='send' || !d.text.trim()))return false
  d.busy=true
  d.notice=d.cost=undefined
  d.checked=false
  try{
    if(!cmd){
      const retry=typeof intent==='object'?intent:undefined
      const saved=storage.save(d)
      cmd={...(d.mode==='group'?{mode:'group' as const,stamp}:d.mode==='online'?{mode:'online' as const,preview}:{}),operationId:crypto.randomUUID(),conversationId:d.conversationId,revision:d.revision,
        messageId:retry?.messageId??crypto.randomUUID(),text:retry?'':d.text,retry:retry?.rewrite?undefined:retry?.id,rewrite:retry?.rewrite}
      d.sending=cmd
      d.preparing=true
      if(!retry){d.text='';d.caret=0;d.dirty=false}
      storage.journal(d)
      if(!await saved){
        restoreText(d,cmd)
        d.sending=undefined
        return false
      }
      d.preparing=false
      d.sending=cmd={...cmd,revision:d.revision}
    }
    if(intent==='confirm' && cmd.mode==='online'){
      try{
        if(!cmd.preview || !cmd.budget || cmd.approved==null)throw new Error()
        const {cost}=await post('chat/cost',{preview:cmd.preview,budget:cmd.budget,estimate:cmd.approved})
        if(!guid(cost))throw new Error()
        d.sending=cmd={...cmd,cost,approved:undefined,budget:undefined}
      }catch{
        restoreText(d,cmd)
        d.sending=undefined
        d.notice='费用批准未生效，请重新核对本轮请求。'
        return false
      }
    }
    // 费用确认后也先记录将要提交的完整快照，恢复时仍只允许核对。
    storage.journal(d)
    if(intent==='withdraw'){
      try{
        const answer=await post('chat/withdraw',cmd)
        if(answer.state==='withdrawn'){
          restoreText(d,cmd)
          d.sending=undefined
          d.notice='原操作未提交，预览已作废。请重新核对后再发送。'
          return false
        }
      }catch{ /* 仍保留原操作并只读核对 */ }
      intent='check'
    }
    const result=intent==='check'?await checkSend(post,cmd):await execute(post,cmd)
    switch(result.state){
      case 'committed':
        if(!cmd.retry && !cmd.rewrite){
          d.revision=Math.max(d.revision,cmd.revision+1)
          d.dirty=!!d.text
        }
        if(intent==='check' || intent==='resend')d.notice='已确认发送成功。'
        d.sending=undefined
        return true
      case 'approval':
        d.cost=result.estimate+' '+result.currency
        d.sending={...cmd,approved:result.estimate,budget:result.budget}
        break
      case 'rejected':
        d.notice='发送被拒绝。'+result.reason
        restoreText(d,cmd)
        d.sending=undefined
        break
      default:
        d.checked=result.state==='unknown'
        d.notice=d.checked && cmd.mode==='online'?'尚未查到提交记录。请继续核对，避免重复付费。':d.checked?'暂未查到提交记录，结果仍未知。可以继续核对，或按原操作重发。':'发送结果未知，请核对发送。'
    }
    return false
  }finally{
    d.preparing=d.busy=false
    storage.journal(d)
    if(!d.sending && !d.error)void storage.save(d)
  }
}

export function pendingCopy(id:string,raw?:string):Send|undefined{
  if(!raw)return
  try{
    const cmd=JSON.parse(raw)
    if(cmd.conversationId===id && guid(cmd.operationId) && guid(cmd.messageId) &&
      Number.isSafeInteger(cmd.revision) && cmd.revision>=0 && typeof cmd.text==='string' && cmd.text.length<=8000 &&
      (cmd.rewrite?guid(cmd.rewrite.messageId) && cmd.text==='' && !cmd.retry:cmd.retry==null?cmd.text.trim():guid(cmd.retry) && cmd.text===''))return cmd
  }catch{ /* 无法核对的恢复副本仍允许阅读 */ }
}
