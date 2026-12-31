<script setup lang="ts">
import {computed,ref,watch} from 'vue'
import {X,RefreshCw,Trash2,Check} from '@lucide/vue'
import {api,connected} from './service'
import type {Line,Room,Progress,Rewrite} from './chat'

const props=defineProps<{room:Room;progress?:Progress|null;online:boolean;locked:boolean}>()
const emit=defineEmits<{refresh:[];generate:[intent:Progress];discard:[]}>()
type RecordView={trigger?:string;problem?:string;editions:{version:number;text:string;current:boolean}[]}
type Edit={operationId:string;conversationId:string;target:Rewrite;candidate?:string;confirmation?:string}
type Impact={confirmation:string;inputs:number;replies:number;invalidates:boolean}
const dialog=ref<HTMLDialogElement>(),record=ref<RecordView>(),target=ref<Rewrite>(),busy=ref(false)
const message=ref(''),intent=ref<Edit>(),impact=ref<Impact>(),uncertain=ref(false),mode=ref('')
const life=ref(false)
const candidate=computed(()=>!life.value && props.progress?.state==='candidate' && props.progress.target===target.value?.messageId?props.progress:undefined)
let generation=0
function close(){generation++;dialog.value?.close();record.value=undefined;intent.value=undefined;impact.value=undefined}
watch([()=>props.room.history,()=>props.room.last,()=>props.room.archived,connected],close)
async function open(line?:Line,retired=false){
  const id=line?.id??candidateId()
  if(!id || !connected.value)return
  close()
  const seq=++generation
  target.value=undefined
  life.value=!!line?.life
  mode.value=line?.mode??props.progress?.mode??'demo'
  busy.value=true;message.value='';uncertain.value=false
  dialog.value?.showModal()
  try{
    const view:RecordView=await api('chat/'+props.room.id+'/messages/'+id)
    if(seq!==generation)return
    const current=view.editions.find(e=>e.current)
    if(retired && !current){record.value=view;return}
    if(!current || line && current.version!==line.version)throw new Error('消息已更新，请关闭后重读。')
    target.value={messageId:id,version:current.version,history:props.room.history,last:props.room.last}
    record.value=view
  }catch(e){if(seq===generation)message.value=(e as Error).message}
  finally{if(seq===generation)busy.value=false}
}
function candidateId(){return props.progress?.target}
function generate(){
  if(life.value || !record.value?.trigger || !target.value || busy.value || props.room.archived || props.locked)return
  emit('generate',{id:crypto.randomUUID(),messageId:record.value.trigger,rewrite:target.value,state:'waiting',canRetry:true,text:'',notice:'',charge:null})
  close()
}
async function revise(adopt=false){
  if(!target.value || busy.value || props.locked || props.room.archived || !connected.value)return
  const seq=generation
  busy.value=true;message.value=''
  try{
    if(!intent.value){
      const edit:Edit={operationId:crypto.randomUUID(),conversationId:props.room.id,target:target.value,candidate:adopt?candidate.value?.id:undefined}
      if(adopt && !edit.candidate)throw new Error('候选已失效，请重新核对。')
      const preview:Impact=await api('chat/impact',edit)
      if(seq!==generation)return
      intent.value=edit
      if(preview.confirmation){
        edit.confirmation=preview.confirmation
        impact.value=preview
        return
      }
    }
    const result=await api(uncertain.value?'chat/revision-status':'chat/revise',intent.value)
    if(seq!==generation)return
    if(result.committed || result.state==='committed'){close();emit('refresh');return}
    uncertain.value=true;message.value='暂未确认修订结果，可继续核对。'
  }catch(e){
    if(seq!==generation)return
    if(intent.value && (e as {status?:number}).status!==400){
      uncertain.value=true;message.value='结果未知，请核对修订。不会自动重复操作。'
    }else{intent.value=undefined;impact.value=undefined;message.value=(e as Error).message}
  }finally{if(seq===generation)busy.value=false}
}
defineExpose({open})
</script>
<template>
  <dialog ref="dialog" class="chat-sheet" aria-label="消息与版本" @cancel="close">
    <header><h2>{{impact?'核对历史影响':candidate?'对比人物回复':'消息与版本'}}</h2>
      <button aria-label="关闭版本" @click="close"><X/></button></header>
    <div class="sheet-body">
      <p v-if="busy" role="status">正在核对…</p>
      <p v-if="message" role="alert">{{message}}</p>
      <section v-if="impact" data-impact>
        <p>原版将退出当前历史，仅供获准回看。已产生的费用保留。</p>
        <p v-if="impact.invalidates">当前生成或待采纳候选将失效。</p>
        <p v-if="impact.inputs">保留后续 {{impact.inputs}} 条本人消息。</p>
        <p v-if="impact.replies">保留后续 {{impact.replies}} 条人物回复。可能受原文影响的在线回复不再作为历史发送。</p>
      </section>
      <template v-else-if="record">
        <p>{{mode==='online'?'在线私聊':'本地模拟'}} · {{room.archived?'仅供回看。':!target?'已停用，仅供回看。':candidate?'采纳只替换这一条，不再计费。':'删除会停用当前消息，历史费用保留。'}}</p>
        <section v-if="candidate" class="alternative"><b>候选 · 尚未采纳</b><div data-alternative>{{candidate.text}}</div></section>
        <section v-for="edition in record.editions" :key="edition.version">
          <b>第 {{edition.version}} 版 · {{edition.current?'当前':'仅回看'}}</b><div>{{edition.text}}</div>
        </section>
        <p v-if="life">生活发言不能重新生成。</p>
        <p v-else-if="room.archived">{{room.archiveReason}}</p>
        <p v-else-if="record.problem">{{record.problem}}</p>
        <p v-else-if="record.trigger && (mode==='online')!==online">请先切换到{{online?'本地模拟':'在线私聊'}}再重新生成。</p>
        <p v-else-if="record.trigger && !candidate">{{progress?.state==='waiting' || progress?.state==='candidate'?'请先停止生成或处理已有候选。':'重新生成只使用原提问及此前获准的内容。原回复保留到你采纳为止。'}}</p>
      </template>
    </div>
    <footer v-if="record">
      <button @click="close">取消</button>
      <button v-if="uncertain || impact" class="primary" data-revision-confirm :disabled="busy || locked" @click="revise()">{{uncertain?'核对修订':intent?.candidate?'确认采纳':'确认删除'}}</button>
      <template v-else-if="target && !room.archived">
        <button v-if="candidate" data-discard :disabled="busy || locked" @click="emit('discard');close()">放弃候选</button>
        <button v-else data-delete-message :disabled="busy || locked" @click="revise()"><Trash2/>删除消息</button>
        <button v-if="candidate" class="primary" data-adopt :disabled="busy || locked" @click="revise(true)"><Check/>采纳候选</button>
        <button v-else-if="!life && record.trigger && !record.problem && (mode==='online')===online" data-regenerate class="primary"
          :disabled="busy || locked || progress?.state==='waiting' || progress?.state==='candidate'" @click="generate"><RefreshCw/>{{online?'预览重生成':'重新生成'}}</button>
      </template>
    </footer>
  </dialog>
</template>
<style scoped>
section {margin-top:12px;padding:12px 15px;background:var(--input);border:1px solid var(--line);border-radius:10px}
section div {white-space:pre-wrap;user-select:text;line-height:1.8;margin-top:6px}
section b {font-size:13px;color:var(--secondary)}
.alternative {background:var(--selected);border-color:var(--accent)}
.alternative b {color:var(--accent)}
[data-delete-message],[role=alert] {color:var(--warn)}
</style>
