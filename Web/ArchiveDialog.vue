<script setup lang="ts">
import {computed,onBeforeUnmount,ref,watch} from 'vue'
import {Archive,RotateCcw,Trash2,X} from '@lucide/vue'
import {api,connected} from './service'

type Action='archive'|'restore'|'delete'
type Target={kind:'world'|'card'|'group'|'private';id:string;action:Action}
type Impact=Target & {name:string;token:string;allowed:boolean;effects:string[];blockers:string[]}
type Command=Target & {token:string;operationId:string}
const props=defineProps<{current?:string;prepare:()=>Promise<boolean>}>()
const emit=defineEmits<{applied:[target:Target];refresh:[]}>()
const labels={archive:'归档',restore:'恢复',delete:'永久删除'}
const dialog=ref<HTMLDialogElement>(),scope=ref(''),target=ref<Target>(),impact=ref<Impact>()
const busy=ref(false),loading=ref(false),checked=ref(false),error=ref(''),pending=ref<Command>()
let serial=0
const removing=computed(()=>target.value?.action==='delete')
const enabled=computed(()=>connected.value && !busy.value && !pending.value && !!impact.value?.allowed &&
  !impact.value.blockers.length && target.value?.id===props.current && (!removing.value || checked.value))
function reset(){
  serial++
  impact.value=undefined
  checked.value=loading.value=false
  error.value=''
}
function close(){
  if(busy.value)return
  reset()
  dialog.value?.close()
  if(pending.value)emit('refresh')
  target.value=pending.value=undefined
}
function open(kind:Target['kind'],id:string,action:Action,label:string){
  if(id!==props.current || busy.value || dialog.value?.open)return
  scope.value=label
  target.value={kind,id,action}
  dialog.value?.showModal()
  void preview()
}
async function preview(){
  const item=target.value
  if(!item || pending.value || busy.value || !connected.value)return
  reset()
  const seq=serial
  loading.value=true
  try{
    const saved=await props.prepare()
    if(seq!==serial)return
    if(!saved)throw new Error('输入或阅读位置尚未保存。请先核对，再继续操作。')
    const view:Impact=await api('archive/preview',item,AbortSignal.timeout(15000))
    if(seq!==serial)return
    if(view.kind!==item.kind || view.id!==item.id || view.action!==item.action || !view.name ||
      !Array.isArray(view.effects) || !Array.isArray(view.blockers) || view.allowed && !view.token)
      throw new Error('对象或操作已变化，请重新核对。')
    impact.value=view
  }catch(e){
    if(seq===serial)error.value=e instanceof Error && e.name==='Error'?e.message:'未能读取影响，请重新核对。'
  }finally{if(seq===serial)loading.value=false}
}
async function confirm(){
  if(!enabled.value || !target.value || !impact.value)return
  pending.value={...target.value,operationId:crypto.randomUUID(),token:impact.value.token}
  await perform(false)
}
async function perform(check=true){
  const command=pending.value,item=target.value
  if(!command || !item || busy.value || !connected.value)return
  busy.value=true
  error.value=''
  try{
    const result=await api(check?'archive/status':'archive/apply',command,AbortSignal.timeout(15000))
    if(result?.applied!==true)throw new Error()
    pending.value=undefined
    busy.value=false
    close()
    emit('applied',item)
  }catch(e){
    reset()
    if(e instanceof Error && 'status' in e && [400,403,404,409].includes(Number(e.status))){
      pending.value=undefined
      error.value=e.message
      emit('refresh')
    }else{
      error.value='尚未确认结果。请核对原操作，或关闭后刷新列表。不会自动重试。'
    }
  }finally{busy.value=false}
}
watch(()=>props.current,()=>{if(target.value && !pending.value)close()})
watch(connected,ok=>{
  if(!target.value || busy.value)return
  if(!ok)reset()
  else if(pending.value)void perform()
  else void preview()
})
onBeforeUnmount(reset)
defineExpose({open})
</script>
<template>
  <dialog ref="dialog" class="archive-sheet" data-archive-dialog aria-labelledby="archive-title" @cancel.prevent="close">
    <div class="top">
      <h2 id="archive-title" :class="{danger:removing}">
        <Trash2 v-if="removing"/><RotateCcw v-else-if="target?.action==='restore'"/><Archive v-else/>
        {{target && labels[target.action]}}{{scope}}
      </h2>
      <button aria-label="关闭影响预览" :disabled="busy" @click="close"><X/></button>
    </div>
    <div class="review">
      <small v-if="target">编号 {{target.id}}</small>
      <p v-if="!connected" role="alert">连接已断开。请在重连后核对最新状态。</p>
      <p v-else-if="error" role="alert">{{error}}</p>
      <p v-else-if="loading" role="status">正在核对影响…</p>
      <template v-if="impact">
        <h3>{{impact.name}}</h3>
        <ul><li v-for="(line,i) in impact.effects" :key="i">{{line}}</li></ul>
        <div v-if="!impact.allowed || impact.blockers.length" data-archive-blocked role="alert">
          <b>暂时无法{{labels[impact.action]}}</b>
          <ul><li v-for="(line,i) in impact.blockers" :key="i">{{line}}</li></ul>
        </div>
        <label v-else-if="removing" class="danger">
          <input type="checkbox" data-delete-check v-model="checked" :disabled="busy">
          我已核对「{{impact.name}}」和删除范围，了解永久删除后无法恢复。
        </label>
        <p v-else-if="impact.action==='archive'">可从「已归档」找回。恢复后需手动发起新操作。</p>
      </template>
    </div>
    <div class="actions">
      <button data-archive-cancel :disabled="busy" @click="close">{{pending?'关闭':'取消'}}</button>
      <button v-if="pending" data-archive-status :disabled="busy || !connected" @click="perform()">{{busy?'处理中…':'核对原操作'}}</button>
      <button v-else-if="error || impact && !impact.allowed" data-archive-preview :disabled="!connected || loading" @click="preview">重新核对</button>
      <button v-else-if="impact" data-archive-confirm :disabled="!enabled" :class="{remove:removing}" @click="confirm">确认{{labels[impact.action]}}</button>
    </div>
  </dialog>
</template>
<style scoped>
.archive-sheet {width:min(520px,94vw);max-height:90dvh;overflow:hidden;padding:0;border:1px solid var(--edge);border-radius:var(--card-radius);background:var(--base);color:var(--ink)}
.archive-sheet[open] {display:flex;flex-direction:column}
.archive-sheet::backdrop {background:#080914b8}
.top,.actions {display:flex;align-items:center;gap:8px;padding:12px 16px;flex:none}
.top {justify-content:space-between;border-bottom:1px solid var(--line)}
.archive-sheet h2 {font:600 18px/1.45 var(--ui);margin:0}
.actions {justify-content:flex-end;border-top:1px solid var(--line)}
.review {padding:16px 22px;overflow:auto;overflow-wrap:anywhere;line-height:1.75;color:var(--body);user-select:text}
.review small {color:var(--muted)}
h3 {margin:4px 0 12px;color:var(--ink);font-size:18px}
ul {margin:8px 0;padding-left:20px}
li {margin-block:5px}
label,[data-archive-blocked] {margin-top:16px;padding:12px 14px;border-radius:var(--radius);background:var(--raised)}
label {display:flex;gap:10px;cursor:pointer}
input {width:16px;height:16px;flex:none;margin:4px 0}
.archive-sheet [role=alert] {color:var(--warn)}
.archive-sheet .danger {color:var(--error)}
.archive-sheet button {min-height:36px;padding:8px 12px}
.archive-sheet button:disabled {cursor:default;opacity:.6}
.archive-sheet .actions button[data-archive-confirm] {color:var(--on-action);background:var(--action);font-weight:600}
.archive-sheet .actions button[data-archive-confirm].remove {background:var(--error)}
.archive-sheet .actions button[data-archive-confirm]:enabled:hover {filter:brightness(1.1);color:var(--on-action)}
</style>
