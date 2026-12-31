<script setup lang="ts">
import {computed,onBeforeUnmount,onMounted,shallowRef,ref,watch} from 'vue'
import {api,changes,connected} from './service'
import {automaticStates,validDaily,validStatus,type LifeStatus} from './life'
const props=defineProps<{branch:string;revision:string}>()
const summary=shallowRef<LifeStatus>(),failed=ref(false)
const queue=computed(()=>{
  const q=summary.value?.queue
  if(q && [q.waiting,q.running,q.skipped].every(n=>Number.isSafeInteger(n) && n>=0) &&
    (q.next===null || typeof q.next==='string'))return q
})
const ledgers={simulation:'本地模拟',online:'在线账本'}
const signals=['life','clock','archive','chat']
let serial=0,timer=0
async function refresh(){
  const ticket=++serial
  if(!connected.value || !props.branch)return
  try{
    const data:LifeStatus=await api('life/status',undefined,AbortSignal.timeout(10000))
    if(ticket!==serial)return
    if(!validStatus(data,props.branch,props.revision))throw new Error()
    summary.value=data
    failed.value=false
  }catch{
    if(ticket!==serial)return
    summary.value=undefined
    failed.value=true
  }
}
watch([()=>props.branch,()=>props.revision,connected],()=>{
  summary.value=undefined
  failed.value=false
  void refresh()
},{immediate:true})
onMounted(()=>{
  for(const key of signals)changes.on(key,refresh)
  timer=window.setInterval(()=>{if(!document.hidden && !failed.value)void refresh()},30000)
})
onBeforeUnmount(()=>{
  ++serial
  window.clearInterval(timer)
  for(const key of signals)changes.off(key,refresh)
})
</script>
<template>
  <div data-clock="summary" class="summary">
    <div class="state">
      <strong data-clock="automatic">{{summary?automaticStates[summary.control?.state??'off']:'自动互动状态待核对'}}</strong>
      <span v-if="summary">本人待办 {{summary.pending}} 项</span>
    </div>
    <template v-if="summary">
      <p>{{summary.reason}}</p>
      <p v-if="summary.control?.generation">本地模拟 · 已选 {{summary.control.rooms.length}} 个会话
        <template v-if="summary.control.next"> · 下次检查（故事时间）{{summary.control.next.replace('T',' ')}}</template>
      </p>
      <p v-if="queue" data-clock="queue">待执行 {{queue.waiting}} 项 · 执行中 {{queue.running}} 项 · 已跳过 {{queue.skipped}} 项
        <span v-if="queue.next"> · 下次检查 {{queue.next.replace('T',' ')}}</span>
      </p>
      <p v-else>队列状态暂不可用。</p>
      <details open>
        <summary>今日用量 · 资料库合计</summary>
        <div class="ledgers">
          <div v-for="(title,key) in ledgers" :key="key">
            <strong>{{title}}</strong>
            <template v-if="validDaily(summary.usage[key])">
              <p>主动消息已送达 {{summary.usage[key]!.delivered}} 条</p>
              <p>后台请求 {{summary.usage[key]!.requests}} / {{summary.usage[key]!.limit}} 次</p>
              <p>已结算 {{summary.usage[key]!.settled}} {{summary.usage[key]!.currency}} · 待核 {{summary.usage[key]!.pending}} 笔</p>
            </template>
            <p v-else>用量暂不可核对，请查阅账本。</p>
          </div>
        </div>
        <p>结算含前台使用，模拟不扣费。后台次数或费用达限不影响时钟。</p>
      </details>
    </template>
    <div v-else-if="failed" role="alert">待办和用量暂不可用。
      <button data-clock="retry-summary" @click="refresh">重试读取</button>
    </div>
    <p v-else>正在读取本人待办与今日用量…</p>
  </div>
</template>
<style scoped>
.summary {margin:10px 0;font-size:13px;color:var(--body);font-variant-numeric:tabular-nums}
.state {display:flex;justify-content:space-between;gap:8px;flex-wrap:wrap}
.state span,summary,button {color:var(--accent)}
p {font-size:13px;margin:4px 0;line-height:1.6}
.ledgers {display:grid;grid-template-columns:repeat(auto-fit,minmax(min(195px,100%),1fr));gap:14px;
  margin-block:8px;border-block:1px solid var(--line);padding:10px 0}
button {padding:4px;display:inline-flex}
</style>
