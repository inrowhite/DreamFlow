<script setup lang="ts">
import {computed,nextTick,onBeforeUnmount,ref,watch} from 'vue'
import {BookOpen,MessagesSquare,X} from '@lucide/vue'
import {api,connected} from './service'

type Command={operationId:string;action:'import'|'remove';batchId:string|null;revision:string}
type Preview={
  revision:string;batchId:string|null;worldId:string|null;branchId:string|null;groupId:string|null
  version:string;worldName:string;groupName:string;origin:string
  roles:{name:string;background:string;voice:string;goal:string}[]
  conflicts:string[];canVisit:boolean;canRemove:boolean;blockers:string[];archived:string[];receiptBatchId:string|null
}
const props=defineProps<{prepare:()=>Promise<boolean>;refresh:()=>Promise<void>}>()
const emit=defineEmits<{visit:[worldId:string,branchId:string,groupId:string|null]}>()
const dialog=ref<HTMLDialogElement>(),heading=ref<HTMLElement>(),panel=ref<HTMLElement>()
const item=ref<Preview>(),pending=ref<Command>(),removing=ref(false),removed=ref(false)
const loading=ref(false),busy=ref(false),error=ref(''),notice=ref('')
const locked=computed(()=>!connected.value || busy.value || loading.value)
const enabled=computed(()=>!locked.value && !pending.value && !removed.value && !!item.value &&
  (removing.value ? item.value.batchId && item.value.canRemove && !item.value.blockers.length : !item.value.batchId))
let serial=0
function reset(){
  serial++
  item.value=undefined
  loading.value=removing.value=removed.value=false
  error.value=notice.value=''
}
function focus(){
  void nextTick(()=>{
    if(!dialog.value?.open)return
    if(panel.value)panel.value.scrollTop=0
    heading.value?.focus({preventScroll:true})
  })
}
function close(){
  if(busy.value)return
  reset()
  dialog.value?.close()
}
function open(){
  if(busy.value || dialog.value?.open)return
  dialog.value?.showModal()
  if(pending.value)void confirm(true)
  else void preview()
}
function valid(view:Preview){
  return view?.revision?.length===64 && view.version && view.worldName && view.groupName &&
    Array.isArray(view.blockers) && Array.isArray(view.archived) && Array.isArray(view.conflicts) &&
    Array.isArray(view.roles) && (view.batchId ? !view.canVisit || view.worldId && view.branchId && view.groupId :
      view.batchId===null && view.roles.length===3 && !view.canVisit && !view.canRemove)
}
async function preview(remove=false){
  if(locked.value || pending.value || !dialog.value?.open)return
  const prior=item.value?.batchId
  reset()
  const ticket=serial
  loading.value=true
  try{
    const ready=await props.prepare()
    if(ticket!==serial)return
    if(!ready)throw new Error('输入或阅读位置尚未保存。核对后再继续。')
    const view:Preview=await api('examples')
    if(ticket!==serial)return
    if(!valid(view) || remove && (!prior || view.batchId!==prior))throw new Error('示例批次已变化，请重新核对。')
    item.value=view
    removing.value=remove
  }catch(e){
    if(ticket===serial)error.value=e instanceof Error && e.name==='Error'?e.message:'未能读取示例，请重新核对。'
  }finally{
    if(ticket===serial){loading.value=false;focus()}
  }
}
async function confirm(check=false){
  if(locked.value || !dialog.value?.open)return
  if(!check){
    if(!enabled.value || !item.value)return
    pending.value={operationId:crypto.randomUUID(),action:removing.value?'remove':'import',
      batchId:item.value.batchId,revision:item.value.revision}
  }
  const cmd=pending.value
  if(!cmd)return
  busy.value=true
  error.value=''
  try{
    const view:Preview=await api(check?'examples/status':'examples',cmd,AbortSignal.timeout(15000))
    if(!valid(view) || !connected.value)throw new Error()
    if(cmd.action==='remove' && view.receiptBatchId && view.receiptBatchId!==cmd.batchId)throw new Error()
    pending.value=undefined
    reset()
    item.value=view
    if(!view.receiptBatchId)notice.value='暂未查到原回执。以下是当前状态，未自动重试。'
    else if(cmd.action==='import' && view.receiptBatchId===view.batchId)notice.value='导入完成。下方显示该批次当前的状态。'
    else if(cmd.action==='remove' && !view.batchId){
      removed.value=true
      notice.value='示例已移出日常使用。'
    }else notice.value='原操作已完成。当前批次有变，请核对最新状态。'
    try{await props.refresh()}
    catch{error.value='列表刷新失败，请在重新连接后核对。'}
  }catch(e){
    reset()
    if(e instanceof Error && 'status' in e && [400,403,404,409].includes(Number(e.status))){
      pending.value=undefined
      error.value=e.message
    }else error.value='提交结果尚未确认。请核对原操作，不会自动重发。'
  }finally{busy.value=false;focus()}
}
function visit(group:boolean){
  const view=item.value
  if(locked.value || pending.value || !view?.worldId || !view.branchId || group && (!view.canVisit || !view.groupId))return
  close()
  emit('visit',view.worldId,view.branchId,group?view.groupId:null)
}
watch(connected,ok=>{
  if(!dialog.value?.open || busy.value)return
  if(!ok)reset()
  else if(pending.value)void confirm(true)
  else void preview()
})
onBeforeUnmount(reset)
defineExpose({open})
</script>

<template>
  <dialog ref="dialog" data-example="dialog" class="example-sheet" aria-labelledby="example-title" @cancel.prevent="close">
    <div class="title">
      <h2 id="example-title" ref="heading" tabindex="-1"><BookOpen/>{{removing?'移除影响':'九州仙途 · 示例'}}</h2>
      <button aria-label="关闭示例" :disabled="busy" @click="close"><X/></button>
    </div>
    <section ref="panel" class="review" tabindex="0" aria-label="示例内容">
      <div role="status" data-example="status">
        <p v-if="busy">{{pending?'正在核对操作…':'正在刷新列表…'}}</p>
        <p v-else-if="loading">正在核对本机资料…</p>
        <p v-else-if="notice">{{notice}}</p>
      </div>
      <p v-if="!connected" role="alert">与本机服务失去连接。恢复后请核对当前批次。</p>
      <p v-else-if="error" role="alert">{{error}}</p>
      <template v-if="item">
        <template v-if="removed">
          <h3>已归档</h3>
          <p>原世界和三个角色原型已归档。生活分支、世界版本与听雨阁随世界暂停，可在「已归档」中分别找回世界和原型。</p>
          <h3>仍然保留</h3>
          <p>没有永久删除。备份、费用与原有资料不变。再次导入会建立独立的新批次。</p>
        </template>
        <template v-else-if="!item.batchId">
          <h3>{{item.worldName}} · 听雨阁</h3>
          <p>{{item.origin}}</p>
          <ul class="people">
            <li v-for="role in item.roles" :key="role.name">
              <strong>{{role.name}}</strong><span>{{role.background}}{{role.goal}}{{role.voice}}</span>
            </li>
          </ul>
          <p>新建普通世界和默认生活分支、分支内的「我」、三份原型和对应世界版本及实例。四个人用传音玉佩交流，群里没有预写消息。</p>
          <p>档案按公开、本人私有、作者隐藏和未分类保存，片段仅留在本机。不会更改已有世界、会话、模型或后台分支。</p>
          <ul v-if="item.conflicts.length" class="conflicts">
            <li v-for="line in item.conflicts" :key="line">{{line}}</li>
          </ul>
          <p class="hint">导入、移除与本人单发不联网、不计费。无需密钥，主动邀请「模拟回应」只记模拟账。另行批准在线请求才会外发，可能收费。</p>
        </template>
        <template v-else>
          <small>素材 {{item.version}}　批次 {{item.batchId.slice(0,8)}}</small>
          <h3>{{item.worldName}} · {{item.groupName}}</h3>
          <template v-if="removing">
            <div v-if="!item.canRemove" role="alert" data-example="blocked">
              <strong>移除受阻，未移除任何内容</strong>
              <ul><li v-for="line in item.blockers" :key="line">{{line}}</li></ul>
              <p>保留整个批次和原访问入口。若只想收起部分内容，可在世界、角色或会话中分别归档。</p>
            </div>
            <template v-else>
              <p>将从日常列表移除本批示例。归档「{{item.worldName}}」和沈清霜、林远、白夜三个原型。默认生活、分支内的「我」、三个世界版本和听雨阁随世界暂停。</p>
              <p>不会永久删除。世界和原型可分别从「已归档」恢复。再次导入会建立新批次。</p>
              <p>本机恢复副本不随示例移除。临时试聊正常退出时会清除，异常退出后最多保留 24 小时。</p>
            </template>
            <p class="hint">保留其他世界、同名人物、历史、图片、备份和费用记录。不会发起请求或核销费用。</p>
          </template>
          <template v-else-if="item.canVisit">
            <p>可从成员卡查看人物或进入私聊，再返回同一个群。</p>
            <p class="hint">试着问「明天谁先过河？」发送后点「模拟回应」。本人单发只保存原话。模拟不联网，在线请求需另行批准，可能收费。</p>
          </template>
          <p v-else>原群暂不可用。请分别查看世界、角色和聊天的「已归档」。恢复世界不会一并恢复单独归档的角色或会话，已删除内容不会自动补建。</p>
          <div v-if="item.archived.length">
            <strong>已归档</strong>
            <ul><li v-for="line in item.archived" :key="line">{{line}}</li></ul>
          </div>
        </template>
      </template>
    </section>
    <div class="actions">
      <button data-example="cancel" :disabled="busy" @click="close">{{removing?'取消':'关闭'}}</button>
      <button v-if="pending" data-example="refresh" :disabled="locked" @click="confirm(true)">核对原操作</button>
      <button v-else-if="error" data-example="refresh" :disabled="locked" @click="preview()">重新核对</button>
      <button v-else-if="removed" data-example="again" :disabled="locked" @click="preview()">再次导入</button>
      <template v-else-if="item">
        <template v-if="item.batchId">
          <button v-if="!removing" data-example="remove" :disabled="locked" @click="preview(true)">预览移除影响</button>
          <template v-if="!removing || !item.canRemove">
            <button v-if="item.worldId && item.branchId" data-example="world" :disabled="locked" @click="visit(false)">查看世界</button>
            <button v-if="item.canVisit" class="primary" data-example="visit" :disabled="locked" @click="visit(true)">
              <MessagesSquare/>进入{{item.groupName}}
            </button>
          </template>
        </template>
        <button v-if="!item.batchId || removing && item.canRemove" data-example="confirm" :disabled="!enabled"
          class="primary" @click="confirm()">{{removing?'确认移除':'确认导入'}}</button>
      </template>
    </div>
  </dialog>
</template>

<style scoped>
.example-sheet {width:min(560px,94vw);max-height:90dvh;padding:0;overflow:hidden;border:1px solid var(--edge);
  border-radius:var(--card-radius);background:var(--base);color:var(--ink)}
.example-sheet[open] {display:flex;flex-direction:column}
.example-sheet::backdrop {background:#080914b8}
.title,.actions {display:flex;align-items:center;gap:8px;flex:none;padding:12px 16px}
.title {justify-content:space-between;border-bottom:1px solid var(--line)}
.actions {flex-wrap:wrap;justify-content:flex-end;border-top:1px solid var(--line)}
h2 {display:flex;align-items:center;gap:10px;margin:0;font:600 18px/1.4 var(--ui)}
h3 {font-size:18px;margin:6px 0;color:var(--ink)}
.review {padding:14px 22px;overflow:auto;line-height:1.7;overflow-wrap:anywhere;color:var(--body);user-select:text}
small {color:var(--muted)}
p {margin:8px 0}
ul {margin:10px 0;padding-left:18px}
li+li {margin-top:6px}
.people {padding:0;list-style:none}
.people li {display:grid;grid-template-columns:4em auto;gap:8px}
strong,[role=status] {color:var(--ink)}
.hint {background:var(--raised);border-radius:var(--radius);padding:10px 14px}
[role=alert],.conflicts {color:var(--warn)}
.example-sheet button {min-height:36px;min-width:0;max-width:100%;padding:8px 12px;white-space:normal;overflow-wrap:anywhere}
.example-sheet button:disabled {opacity:.6;cursor:default}
.example-sheet .primary {font-weight:600;color:var(--on-action);background:var(--action)}
.example-sheet .primary:enabled:hover {filter:brightness(1.1);color:var(--on-action)}
@media (max-width:480px) {
  .title,.actions {padding:8px 10px;gap:4px}
  .review {padding:12px 16px}
  .people li {display:block}
  strong {margin-right:10px}
}
</style>
