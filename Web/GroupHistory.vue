<script setup lang="ts">
import {computed,onBeforeUnmount,ref,watch} from 'vue'
import {X,RefreshCw,Trash2,Check} from '@lucide/vue'
import {api,connected} from './service'
import type {Line,Room,Rewrite,GroupRewrite} from './chat'
import {responseChecks,revisionChecks,type Revision} from './groupOperations'

type RecordView={trigger?:string;problem?:string;editions:{version:number;text:string;current:boolean}[]}
type Impact={confirmation:string|null;inputs:number;replies:number;invalidates:boolean}
type Alternative={roundId:string;target:Rewrite;text:string}
const props=defineProps<{room:Room;lines:Line[];locked:boolean}>()
const emit=defineEmits<{refresh:[];generate:[edit:GroupRewrite]}>()
const dialog=ref<HTMLDialogElement>(),record=ref<RecordView>(),target=ref<Rewrite>(),busy=ref(false)
const message=ref(''),label=ref(''),line=ref<Line>(),candidate=ref<Alternative>(),comparing=ref(false)
const intent=ref<Revision>(),impact=ref<Impact>()
const prior=computed(()=>revisionChecks.get(props.room.id))
const round=computed(()=>props.room.detail?.round)
const waiting=computed(()=>['waiting','sending','candidate'].includes(round.value?.state??''))
const locked=computed(()=>props.locked || busy.value || !connected.value || props.room.archived)
const allowRewrite=computed(()=>!line.value?.life && !waiting.value && !responseChecks.has(props.room.id) && !props.room.detail?.routes.off)
let ticket=0
function close(){
  ticket++
  dialog.value?.close()
  busy.value=comparing.value=false
  message.value=label.value=''
  record.value=target.value=candidate.value=impact.value=intent.value=line.value=undefined
}
onBeforeUnmount(close)
watch([()=>props.room.detail?.stamp,()=>props.room.archived,()=>round.value?.id,()=>round.value?.state,connected],close)
function open(item:Line){
  return read(item.id,item.label,item)
}
function retired(id:string,name:string){return read(id,name,undefined,true)}
function compare(){
  const id=round.value?.rewrite
  if(round.value?.state!=='candidate' || !id)return
  const item=props.lines.find(m=>m.id===id)
  return read(id,item?.label??'人物回复',item)
}
async function read(id:string,name:string,item?:Line,removed=false){
  if(!connected.value || busy.value)return
  close()
  const seq=ticket
  label.value=name
  line.value=item
  comparing.value=!removed && !item?.life && round.value?.state==='candidate' && round.value.rewrite===id
  busy.value=true
  dialog.value?.showModal()
  try{
    const path='groups/'+props.room.id
    const view:RecordView=await api(path+'/messages/'+id)
    if(seq!==ticket)return
    const current=view.editions.find(e=>e.current)
    if(removed && !current){record.value=view;return}
    if(!current || removed || item && current.version!==item.version)throw new Error('消息已更新，请关闭后重读。')
    target.value={messageId:id,version:current.version,history:props.room.history,last:props.room.last}
    record.value=view
    if(comparing.value){
      const result:{item:Alternative|null}=await api(path+'/candidate')
      if(seq!==ticket)return
      const alt=result.item,t=target.value
      if(!alt || alt.roundId!==round.value?.id || alt.target.messageId!==id || alt.target.version!==t.version ||
        alt.target.history!==t.history || alt.target.last!==t.last)throw new Error('未找到有效候选，可重新核对或放弃。')
      candidate.value=alt
    }
  }catch(e){if(seq===ticket)message.value=(e as Error).message}
  finally{if(seq===ticket)busy.value=false}
}
function generate(){
  if(locked.value || !allowRewrite.value || !record.value?.trigger || record.value.problem ||
    !target.value || !line.value || line.value.mine || prior.value)return
  const edit={line:line.value,target:target.value}
  close()
  emit('generate',edit)
}
async function discard(){
  const r=round.value
  if(!comparing.value || locked.value || prior.value || r?.state!=='candidate')return
  const seq=ticket
  busy.value=true
  try{
    if(!await api('groups/discard',{conversationId:props.room.id,roundId:r.id}))throw new Error()
    if(seq===ticket)close()
  }catch{if(seq===ticket)message.value='放弃结果未确认，请先核对当前候选。'}
  finally{if(seq===ticket)busy.value=false;emit('refresh')}
}
async function revise(adopt=false){
  if(!target.value || locked.value || prior.value || comparing.value && !candidate.value)return
  const seq=ticket
  busy.value=true
  message.value=''
  try{
    if(!intent.value){
      const edit:Revision={operationId:crypto.randomUUID(),conversationId:props.room.id,target:target.value,
        candidate:adopt?candidate.value?.roundId:undefined}
      if(adopt!==comparing.value || (adopt && !edit.candidate))throw new Error('请重新核对候选。')
      const result:Impact=await api('groups/impact',edit)
      if(seq!==ticket || !connected.value || props.locked)return
      intent.value=edit
      if(result.confirmation){
        intent.value.confirmation=result.confirmation
        impact.value=result
        return
      }
    }
    const cmd=intent.value
    revisionChecks.set(cmd.conversationId,cmd)
    await submit(cmd,false,seq)
  }catch(e){if(seq===ticket)message.value=(e as Error).message}
  finally{if(seq===ticket)busy.value=false}
}
async function check(){
  if(!connected.value || busy.value || !prior.value)return
  if(!dialog.value?.open)dialog.value?.showModal()
  const seq=ticket
  busy.value=true
  try{await submit(prior.value,true,seq)}
  finally{if(seq===ticket)busy.value=false}
}
async function submit(cmd:Revision,checking:boolean,seq:number){
  try{
    const result=await api(checking?'groups/revision-status':'groups/revise',cmd)
    if(revisionChecks.get(cmd.conversationId)?.operationId!==cmd.operationId)return
    if(result.committed || result.state==='committed'){
      revisionChecks.delete(cmd.conversationId)
      if(seq===ticket)close()
    }else if(checking && (result.state==='unknown' || result.state==='rejected')){
      revisionChecks.delete(cmd.conversationId)
      if(seq===ticket){
        message.value=result.state==='unknown'?'暂未查到修订，未重复提交。请核对最新版本。':'核对未通过，请关闭后重读。'
        target.value=impact.value=intent.value=undefined
      }
    }else throw new Error()
  }catch(e){
    if(revisionChecks.get(cmd.conversationId)?.operationId!==cmd.operationId)return
    if((e as {status?:number}).status===400){
      revisionChecks.delete(cmd.conversationId)
      if(seq===ticket){
        message.value=(e as Error).message+' 请关闭后重读。'
        target.value=impact.value=intent.value=undefined
      }
    }else if(seq===ticket)message.value='修订回执未知，可按原操作核对。不会重复提交。'
  }finally{emit('refresh')}
}
defineExpose({open,retired,compare})
</script>

<template>
  <div v-if="prior && !dialog?.open" class="row warn">有一笔群消息修订待核对。
    <button :disabled="!connected || busy" data-check-revision @click="check">核对修订</button>
  </div>
  <dialog ref="dialog" class="chat-sheet group-history" data-group-history aria-label="群消息与版本" @cancel.prevent="close">
    <header><h2>{{impact?'核对历史影响':comparing?'对比候选':'群消息与版本'}}</h2>
      <button data-close-history aria-label="关闭版本" @click="close"><X/></button></header>
    <div class="sheet-body">
      <p v-if="busy" role="status">正在核对…</p>
      <p v-if="message" role="alert">{{message}}</p>
      <p v-if="label"><strong>{{label}}</strong>
        <template v-if="line"> · 第 {{line.sequence}} 条 · {{line.mine?'本人':line.channel==='online'?'在线':'模拟'}}
          <template v-if="!line.mine"> · {{line.origin || line.senderId?.slice(0,6)}}</template>
        </template>
      </p>
      <section v-if="impact" data-impact>
        <b>{{intent?.candidate?'采纳后将替换当前版本':'删除后将停用当前消息'}}</b>
        <p>仅修订本分支历史。原文仍可获准回看，已发生的费用保留。</p>
        <p v-if="impact.invalidates">当前生成、尚未送达的内容或待采纳候选将失效。</p>
        <p v-if="impact.inputs">保留后续 {{impact.inputs}} 条本人消息。</p>
        <p v-if="impact.replies">保留后续 {{impact.replies}} 条人物回复。受影响的回复不再自动作为历史引用。</p>
      </section>
      <template v-else-if="record">
        <p v-if="room.archived">{{room.archiveReason}} · 仅供回看。</p>
        <p v-else-if="comparing">采纳前原答仍然有效。采纳或放弃都不会再次调用模型。</p>
        <p v-else-if="target">删除会停用当前消息，旧版仅供回看，历史费用保留。</p>
        <section v-if="candidate" class="alternative"><b>候选 · 尚未采纳</b><div data-alternative>{{candidate.text}}</div></section>
        <section v-for="e in record.editions" :key="e.version">
          <b>第 {{e.version}} 版 · {{e.current?'当前':'仅回看'}}</b>
          <div :data-current="e.current?'':undefined">{{e.text}}</div>
        </section>
        <p v-if="line?.life">生活发言不能重新生成。</p>
        <p v-else-if="record.problem">{{record.problem}}</p>
        <p v-else-if="record.trigger && !comparing && !room.archived">{{allowRewrite?'重新生成只请求原发言人，使用当时与当前均获准的内容。':room.detail?.routes.off?'本群已关闭回应。':'请先处理待核对的回应、在途轮次或已有候选。'}}</p>
      </template>
    </div>
    <footer>
      <button @click="close">取消</button>
      <button v-if="prior" class="primary" data-revision-confirm :disabled="busy || !connected" @click="check">核对修订</button>
      <button v-else-if="impact" class="primary" data-revision-confirm :disabled="locked" @click="revise()">{{intent?.candidate?'确认采纳':'确认删除'}}</button>
      <template v-else-if="comparing && !room.archived">
        <button data-discard :disabled="locked" @click="discard">放弃候选</button>
        <button v-if="!candidate" data-recheck-alternative :disabled="locked" @click="compare">重新核对</button>
        <button v-else-if="target" class="primary" data-adopt :disabled="locked" @click="revise(true)"><Check/>采纳候选</button>
      </template>
      <template v-else-if="target && !room.archived">
        <button data-delete-message :disabled="locked" @click="revise()"><Trash2/>删除消息</button>
        <template v-if="line && !line.life && !line.mine && record?.trigger && !record.problem">
          <button v-if="line.channel==='online'" data-regenerate-online class="primary" :disabled="locked || !allowRewrite" @click="generate"><RefreshCw/>预览在线重生成</button>
          <button v-else data-regenerate class="primary" :disabled="locked || !allowRewrite" @click="generate"><RefreshCw/>预览模拟重生成</button>
        </template>
      </template>
    </footer>
  </dialog>
</template>
