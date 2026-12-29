<script setup lang="ts">
import {computed,onBeforeUnmount,ref,watch} from 'vue'
import {Globe,MessagesSquare,X} from '@lucide/vue'
import {api,connected} from './service'
import {demoTarget,sameTarget,type GroupDetail,type GroupResponse,type GroupRewrite,type GroupTarget} from './chat'
import {responseChecks} from './groupOperations'
import {money,pricing,type Quote} from './modelSettings'

type Preview={id:string;expires:string;conversationId:string;inputId:string;proof:string;target:string;messages:{role:string;content:string}[]
  estimate:number;currency:string;confirmCost:boolean;speakers:number;audience:number;actors:string[];excluded:string[];sequences:number[]
  address:string;source:string;mode:'online'|'demo';quote:Quote;reminder:number;payload:unknown}
const props=defineProps<{id:string;detail:GroupDetail;draftRevision:number;disabled:boolean}>()
const emit=defineEmits<{refresh:[];settings:[];groupSettings:[]}>()
const dialog=ref<HTMLDialogElement>(),preview=ref<Preview>(),loading=ref(false),busy=ref(false),error=ref('')
const round=computed(()=>props.detail.round),routes=computed(()=>props.detail.routes)
const onlineDefault=computed(()=>routes.value.effective && !sameTarget(routes.value.effective,demoTarget)?routes.value.effective:null)
const pending=computed(()=>responseChecks.get(props.id))
const blocked=computed(()=>busy.value || props.disabled || !connected.value)
const online=ref(false),history=ref(false),stream=ref(false),costStep=ref(false)
const selected=ref<GroupTarget|null>(null),rewrite=ref<GroupRewrite>(),retry=ref<string>()
const models=computed(()=>routes.value.models.filter(m=>!sameTarget(m.target,demoTarget) &&
  (!rewrite.value?.line.originalTarget || rewrite.value.line.originalTarget.provider===m.target.provider)))
const status:Record<string,string>={waiting:'正在生成',sending:'逐条送达中',empty:'无人回应',done:'回应完成',candidate:'候选待采纳 · 新发言将使候选失效',
  stale:'插话或权限变化，后续已失效',stopped:'已停止',invalid:'格式未通过，整批已拒绝',
  interrupted:'回应中断，未自动重发',failed:'回应失败，请核对预算和演员设置'}
const progress=computed(()=>{
  const r=round.value
  if(!r)return ''
  const delivered=!r.rewrite && r.total?' · 已送达 '+r.delivered+'/'+r.total:''
  const cost=r.charge==='pending'?'用量待核对':r.charge==='settled' && r.amount!=null?'已结算 '+money(r.amount,r.currency??''):
    r.charge==='released'?'预留已释放':r.charge?'预留中':''
  const amount=r.charge && !['released','settled'].includes(r.charge) && r.estimate!=null?(r.charge==='pending'?' · 已预留 ':' ')+money(r.estimate,r.currency??''):''
  const state=r.rewrite && r.state==='done'?'已采纳':r.rewrite && r.state==='stopped'?'重生成已停止或候选已放弃':status[r.state]??'正在核对'
  return (props.detail.canReply?'上一轮 · ':'')+state+delivered+' · '+(r.mode==='online'?'在线':'模拟')+' '+cost+amount
})
const actors=computed(()=>preview.value?.actors.map(id=>{
  const member=props.detail.members.find(m=>m.id===id)
  return [member?.label,member?.period!==member?.label?member?.period:null,id.slice(0,6)].filter(Boolean).join(' · ')
}).join('、'))
let version=0,expiry=0
function clear(){
  version++
  clearTimeout(expiry)
  loading.value=costStep.value=false
  preview.value=undefined
  error.value=''
}
async function dismiss(item?:Preview){
  if(!item?.id || item.conversationId!==props.id || busy.value || pending.value)return
  try{await api('groups/dismiss',{conversationId:props.id,id:item.id})}
  catch{ /* 本机票据未确认撤销时仍有服务端有效期，禁止重发或复用。 */ }
}
function invalidate(){
  const item=preview.value
  clear()
  rewrite.value=undefined
  dialog.value?.close()
  void dismiss(item)
}
function close(){if(!busy.value)invalidate()}
onBeforeUnmount(invalidate)
watch([()=>props.detail.stamp,()=>JSON.stringify(props.detail.routes),()=>props.draftRevision,()=>props.detail.retry,()=>round.value?.id,connected],()=>{
  if(!dialog.value?.open || pending.value)return
  invalidate()
})
async function open(live=false,edit?:GroupRewrite){
  if(blocked.value || pending.value || routes.value.off || dialog.value?.open || !edit && !props.detail.canReply)return
  online.value=live
  rewrite.value=edit
  retry.value=edit?undefined:props.detail.retry??(round.value?.retryable?round.value.id:undefined)
  history.value=stream.value=false
  selected.value=live?edit?.line.originalTarget??onlineDefault.value??(models.value.length===1?models.value[0].target:null):demoTarget
  dialog.value?.showModal()
  await review()
}
function generate(edit:GroupRewrite){void open(edit.line.channel==='online',edit)}
defineExpose({generate})
async function review(){
  if(blocked.value || pending.value || !dialog.value?.open)return
  const old=preview.value
  clear()
  void dismiss(old)
  const target=selected.value
  if(!target){
    error.value=models.value.length?'请先选择本次接收方。':'暂无在线模型。请先配置服务、凭据、报价和预算。'
    return
  }
  const seq=version
  const once=sameTarget(target,routes.value.effective)?null:target
  loading.value=true
  try{
    const next:Preview=await api('groups/preview',{conversationId:props.id,once,rewrite:rewrite.value?.target,
      retry:retry.value,history:history.value,stream:stream.value})
    if(seq!==version){void dismiss(next);return}
    if(next.conversationId!==props.id || next.mode!==(online.value?'online':'demo') || !sameTarget(target,next.quote.request)
      || !next.proof || !next.id || next.confirmCost!==next.quote.needsConfirmation || next.estimate!==next.quote.estimate){
      void dismiss(next)
      throw new Error('回应目标或报价已变化，请重新核对。')
    }
    preview.value=next
    expiry=window.setTimeout(()=>{
      if(seq!==version || pending.value)return
      clear()
      error.value='预览已过期，请重新核对。'
    },Math.max(0,Date.parse(next.expires)-Date.now()))
  }catch(e){if(seq===version)error.value=(e as Error).message}
  finally{if(seq===version)loading.value=false}
}
function showPayload(e:Event){
  const node=e.currentTarget as HTMLDetailsElement
  if(node.open)node.scrollIntoView({block:'start'})
}
async function start(approveCost=false){
  const item=preview.value
  if(blocked.value || pending.value || !item || costStep.value!==approveCost || !dialog.value?.open)return
  if(item.mode==='online' && item.confirmCost && !approveCost){
    costStep.value=true
    return
  }
  const seq=version
  busy.value=true
  error.value=''
  try{
    if(!(Date.parse(item.expires)>Date.now()))throw new Error('预览已过期。')
    const cmd:GroupResponse={operationId:crypto.randomUUID(),conversationId:props.id,inputId:item.inputId,proof:item.proof,
      confirmCost:item.confirmCost,approve:item.mode==='online'}
    if(approveCost){
      const result=await api('groups/cost',{preview:item.id,estimate:item.estimate,budget:item.quote.budgetRevision})
      if(seq!==version || !connected.value || props.disabled)return
      if(!result?.id)throw new Error('未取得费用批准。')
      cmd.cost=result.id
    }
    responseChecks.set(props.id,cmd)
    await submit(cmd,false)
  }catch(e){
    if(seq===version){
      clear()
      error.value=(e as Error).message+' 未发起回应，请重新预览。'
    }
  }finally{busy.value=false}
}
async function check(){
  if(!pending.value || busy.value || !connected.value)return
  busy.value=true
  try{await submit(pending.value,true)}
  finally{busy.value=false}
}
async function submit(cmd:GroupResponse,checking:boolean){
  const id=cmd.conversationId
  try{
    const result=await api(checking?'groups/response-status':'groups/respond',cmd)
    if(responseChecks.get(id)?.operationId!==cmd.operationId)return
    if(checking && result.state==='unknown'){
      responseChecks.delete(id)
      clear()
      error.value='未查到已受理记录。没有重发，请核对会话后重新预览。'
      return
    }
    if(result.state!=='committed' || result.id!==cmd.operationId)throw new Error()
    responseChecks.delete(id)
    clear()
    dialog.value?.close()
  }catch(e){
    if(responseChecks.get(id)?.operationId!==cmd.operationId)return
    clear()
    if((e as {status?:number}).status===400){
      responseChecks.delete(id)
      error.value=(e as Error).message+' 请重新核对。'
    }else error.value='回应受理结果未知。核对仅查询原操作，不会重新生成。'
  }finally{emit('refresh')}
}
</script>

<template>
  <div class="row group-response" aria-live="polite">
    <div>
      <span v-if="error && !dialog?.open" role="alert">{{error}}</span>
      <span v-if="round" data-group-state :title="[round.service,round.model,progress,'轮次 '+round.id.slice(0,6)].filter(Boolean).join(' · ')">{{progress}}</span>
      <button data-group-route :title="[detail.model,...routes.excluded,'打开群设置'].join(' · ')" :disabled="blocked" @click="emit('groupSettings')">
        <template v-if="round?.mode==='online' && round.service">上次使用 {{round.service}} / {{round.model}}　</template>
        {{detail.model}} ▾
      </button>
    </div>
    <button v-if="pending && !dialog?.open" data-check-response :disabled="busy || !connected" @click="check">核对回应</button>
    <template v-else-if="!pending && detail.canReply && !routes.off">
      <button data-invite-reply :disabled="blocked" @click="open()"><MessagesSquare/>模拟回应</button>
      <button data-online-reply :disabled="blocked" @click="open(true)"><Globe/>在线回应</button>
    </template>
  </div>
  <dialog class="chat-sheet new-group group-request-sheet" data-group-preview ref="dialog" @cancel.prevent="close" :aria-label="online?'核对在线回应':'核对本地模拟'">
    <header><h2>{{costStep?'确认超额费用':rewrite?'重新生成这条回复':retry?'再请求一次回应':'邀请人物回应'}}</h2>
      <button :disabled="busy" @click="close" aria-label="关闭回应预览"><X/></button></header>
    <div class="sheet-body">
      <p v-if="pending && busy" role="status">正在核对回应记录…</p>
      <template v-if="!pending">
        <template v-if="online && !costStep">
          <label>本次接收方
            <select data-group-target v-model="selected" :disabled="busy" @change="review">
              <option :value="null" disabled>选择服务与模型</option>
              <option v-if="selected && !models.some(m=>sameTarget(m.target,selected))" :value="selected" disabled>{{selected.model}} · 请核对服务</option>
              <option v-for="m in models" :key="m.target.provider+m.target.model" :value="m.target">{{m.service}} · {{m.target.model}}{{sameTarget(m.target,onlineDefault)?'（当前生效）':''}}</option>
            </select>
          </label>
          <div class="row group-scope">
            <label v-if="!rewrite"><input type="checkbox" data-group-include-history v-model="history" :disabled="busy" @change="review">包含同一授权下的近期在线历史</label>
            <label><input type="checkbox" data-group-stream v-model="stream" :disabled="busy" @change="review">优先流式接收</label>
          </div>
        </template>
        <p v-if="loading" role="status">正在核对接收方和预留金额…</p>
        <p v-if="retry">再次请求可能产生新的费用。不会重复写入本人消息。</p>
        <p v-if="rewrite">只为 {{rewrite.line.label}}（{{rewrite.line.senderId?.slice(0,6)}}）生成第 {{rewrite.line.sequence}} 条的候选。采纳前第 {{rewrite.target.version}} 版仍有效。</p>
        <template v-if="preview">
          <section class="group-bill" :class="{excess:costStep}">
            <strong>{{preview.quote.service}} · {{preview.quote.request.model}}</strong>
            <p>{{preview.source}} · {{online?'在线请求':'本机模拟'}} 1 次 · 预计预留
              <b data-group-estimate>{{money(preview.estimate,preview.currency)}} {{preview.currency}}</b></p>
            <p v-if="online" data-group-address>POST {{preview.address}}</p>
            <p v-if="costStep" data-group-cost>超过单次提醒 {{money(preview.reminder,preview.currency)}}。已确认外发范围，请另行批准这笔费用。日、月硬预算仍生效。</p>
            <p v-else-if="!online">仅记入模拟账本，不产生真实费用。</p>
          </section>
          <template v-if="!costStep">
            <p>全群 {{preview.audience}} 人，{{preview.speakers}} 位可发言 · {{actors}}</p>
            <p v-for="text in preview.excluded" :key="text">{{text}}</p>
            <p v-if="!rewrite">可能无人接话，也可能连续发出多条。插话或停止会保留已送达的部分。</p>
            <p v-if="online && !rewrite">发送本次本人原话、群公开信息和全员可知且允许该服务接收的内容。模拟历史、未采纳候选和草稿不发送。</p>
            <p v-if="online && rewrite">只使用原提问和当时公开的群身份与设定，不带入后续聊天或新资料。</p>
            <p v-if="online">本人原话<br>{{preview.messages.at(-1)?.content}}</p>
            <p v-if="online">附带历史序号 · {{preview.sequences.join('、') || '无'}}</p>
            <p>预计输入 {{preview.quote.request.input}} Token · 最大输出 {{preview.quote.request.output}} Token。按 UTF-8 字节和协议开销估算，最终以回传用量为准。</p>
            <p>{{pricing[preview.quote.price.kind]}} · 每百万 Token 输入 {{preview.quote.price.input}} / 输出 {{preview.quote.price.output}}
              <template v-if="preview.quote.price.cache!=null"> / 缓存 {{preview.quote.price.cache}}</template>
              {{preview.quote.price.currency}} · 折合 {{preview.currency}} × {{preview.quote.price.rate}} · 单次提醒 {{money(preview.reminder,preview.currency)}}</p>
            <details data-group-wire @toggle="showPayload"><summary>{{online?'查看本次在线请求及参数':'查看本次模拟请求'}}</summary>
              <pre class="group-request">{{JSON.stringify(preview.payload,null,2)}}</pre>
            </details>
          </template>
        </template>
      </template>
      <p v-if="error" class="group-error" role="alert">{{error}}</p>
    </div>
    <footer>
      <button data-group-cancel :disabled="busy" @click="close">{{costStep?'拒绝并取消':'取消'}}</button>
      <button v-if="pending" class="primary" :disabled="busy || !connected" data-start-reply @click="check">核对回应</button>
      <button v-else-if="costStep" class="primary" :disabled="blocked" data-approve-group-cost @click="start(true)">批准费用并发送</button>
      <button v-else-if="preview" class="primary" :disabled="blocked" data-start-reply @click="start()">{{online?(preview.confirmCost?'确认外发范围':'批准本次外发'):preview.confirmCost?'确认模拟费用并开始':'开始模拟'}}</button>
      <template v-else>
        <button v-if="online" :disabled="busy" @click="close();emit('settings')">模型与预算设置</button>
        <button data-group-recheck-request :disabled="blocked || loading" @click="review">重新核对</button>
      </template>
    </footer>
  </dialog>
</template>
