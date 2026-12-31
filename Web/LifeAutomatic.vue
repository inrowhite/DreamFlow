<script setup lang="ts">
import {computed,onBeforeUnmount,onMounted,ref,shallowRef,watch} from 'vue'
import {api,connected} from './service'
import {automaticStates,intervals,stampTime,validDaily,validStatus,type LifeStatus,type LifeView} from './life'

type Action='start'|'pause'|'resume'|'revoke'
const props=defineProps<{view:LifeView;enabled:boolean}>()
const emit=defineEmits<{busy:[value:boolean];budget:[];tab:[key:'settings'|'schedule'];room:[id:string]}>()
const snapshot=shallowRef<LifeStatus>()
const status=computed(()=>snapshot.value?.control)
const current=computed(()=>props.view.author===true && props.enabled && connected.value)
const writing=ref(false),checking=ref(false),problem=ref(''),failed=ref(false)
const rooms=ref<string[]>([]),seconds=ref(300),confirmed=ref(false)
const daily=computed(()=>validDaily(snapshot.value?.usage.simulation??null)?snapshot.value?.usage.simulation:undefined)
const granted=computed(()=>!!status.value?.generation)
const paused=computed(()=>status.value?.state==='paused')
const selectable=computed(()=>current.value && !checking.value && !writing.value && !!status.value)
const choices=computed(()=>props.view.rooms.map(room=>{
  const policy=props.view.policies.find(p=>p.roomId===room.id)
  const duplicate=props.view.rooms.some(r=>r.id!==room.id && r.label===room.label)
  const reason=!policy?'偏好待核对':!policy.enabled?'主动发言已关闭':policy.quiet?'免打扰':policy.limit===0?'上限为零':''
  return {...room,name:duplicate?room.label+' · '+room.id.slice(0,8):room.label,reason,limit:policy?.limit}
}))
const included=computed(()=>status.value?.rooms.map(id=>choices.value.find(item=>item.id===id))??[])
function allowed(ids:string[]){
  return ids.length>0 && ids.length<=64 && new Set(ids).size===ids.length &&
    ids.every(id=>choices.value.some(item=>item.id===id && !item.reason))
}
const permitted=computed(()=>{
  const c=status.value,d=daily.value
  if(!selectable.value || !c?.canStart || !d || props.view.paused || d.pending ||
    d.requests>=d.limit || c.dayHeld+c.daySpent>=c.daily || c.monthHeld+c.monthSpent>=c.monthly)return false
  return granted.value?paused.value && allowed(c.rooms):intervals.includes(seconds.value) && allowed(rooms.value)
})
function label(n:number){return n<60?n+' 秒':n<3600?n/60+' 分钟':'1 小时'}
function reset(){
  confirmed.value=false
  rooms.value=[]
  seconds.value=300
}
// 只在当前面板中保留未授权选择，不写入草稿或恢复批准。
watch([rooms,seconds],()=>{confirmed.value=false},{deep:true,flush:'sync'})
watch(()=>props.view.stamp,()=>{confirmed.value=false},{flush:'sync'})
let serial=0,alive=true,timer=0
function accept(data:LifeStatus){
  if(!validStatus(data,props.view.branchId) || !data.control)throw new Error()
  const prev=status.value
  if(!prev || prev.version!==data.control.version || snapshot.value?.revision!==data.revision ||
    prev.generation!==data.control.generation || prev.state!==data.control.state)reset()
  else if(!data.control.canStart || prev.intervalSeconds!==data.control.intervalSeconds ||
    JSON.stringify(prev.rooms)!==JSON.stringify(data.control.rooms) ||
    JSON.stringify(snapshot.value?.usage.simulation)!==JSON.stringify(data.usage.simulation))confirmed.value=false
  snapshot.value=data
  failed.value=false
}
async function refresh(){
  if(!alive || !current.value || writing.value)return
  const ticket=++serial
  checking.value=true
  try{
    const data:LifeStatus=await api('life/status',undefined,AbortSignal.timeout(10000))
    if(ticket===serial)accept(data)
  }catch{
    if(ticket!==serial)return
    snapshot.value=undefined
    failed.value=true
    reset()
  }finally{
    if(ticket===serial)checking.value=false
  }
}
async function change(action:Action){
  const c=status.value
  if(!alive || !selectable.value || !c)return
  const body={branchId:props.view.branchId,version:c.version,action}
  if(action==='start' || action==='resume'){
    if(!permitted.value || !confirmed.value || (action==='start')===granted.value)return
    Object.assign(body,{confirmed:true})
    if(action==='start')Object.assign(body,{rooms:[...rooms.value],intervalSeconds:seconds.value,model:'local'})
  }else if(!granted.value || action==='pause' && paused.value || !['pause','revoke'].includes(action))return
  const ticket=++serial
  writing.value=true
  emit('busy',true)
  confirmed.value=false
  problem.value=''
  try{
    const result:LifeStatus=await api('life/automatic',body,AbortSignal.timeout(15000))
    if(ticket!==serial)return
    accept(result)
  }catch(e){
    if(ticket!==serial)return
    snapshot.value=undefined
    reset()
    problem.value=e instanceof Error && 'status' in e && [400,403,404,409].includes(Number(e.status))
      ?e.message:'操作结果尚未确认。请核对当前状态和模拟账本，不会自动重发。'
  }finally{
    if(ticket===serial){
      writing.value=false
      emit('busy',false)
      await refresh()
    }
  }
}
watch([current,()=>props.view],()=>{
  if(!current.value){
    ++serial
    if(writing.value){
      problem.value='连接或授权范围已变化，操作结果待核对。不会自动重发。'
      writing.value=false
      emit('busy',false)
    }
    checking.value=failed.value=false
    snapshot.value=undefined
    reset()
  }else void refresh()
},{immediate:true,flush:'sync'})
function visible(){
  if(!document.hidden && !failed.value && !checking.value)void refresh()
}
onMounted(()=>{
  document.addEventListener('visibilitychange',visible)
  timer=window.setInterval(visible,30000)
})
onBeforeUnmount(()=>{
  alive=false
  ++serial
  window.clearInterval(timer)
  document.removeEventListener('visibilitychange',visible)
})
</script>

<template>
  <section class="automatic" aria-labelledby="automatic-heading">
    <div class="life-row">
      <h3 id="automatic-heading" data-auto="status" :data-state="status?.state" aria-live="polite">
        {{status?automaticStates[status.state]:'自动互动状态待核对'}}
      </h3>
      <template v-if="granted">
        <button v-if="!paused" data-auto="pause" :disabled="!selectable" @click="change('pause')">暂停自动互动</button>
        <button data-auto="revoke" :disabled="!selectable" @click="change('revoke')">撤销授权</button>
      </template>
    </div>
    <p v-if="problem" role="alert">{{problem}}</p>
    <p v-if="!current">请重新核对生活分支和作者身份。</p>
    <div v-else-if="failed" role="alert">无法核对自动互动状态。请先重新读取，或从托盘核对是否仍在运行。
      <button data-auto="retry" :disabled="checking" @click="refresh">重新读取状态</button>
    </div>
    <template v-else-if="snapshot && status">
      <p data-auto="reason">{{snapshot.reason}}</p>
      <p v-if="status.last" data-auto="last">最近结果 · {{status.last}}</p>
      <p v-if="status.next" data-auto="next">下次检查（故事时间） · {{stampTime(status.next)}}</p>
      <p v-if="writing" role="status">正在核对操作结果…</p>
      <div class="life-pair">
        <div>
          <h4>{{view.world}} / {{view.branch}} <small>{{view.branchId.slice(0,8)}}</small></h4>
          <p>模型 · 本地模拟（demo）<br>不外发、不扣费，不切换在线模型。</p>
          <template v-if="granted">
            <p class="life-hint" data-auto="generation" role="status"
              :aria-label="'本次授权 '+status.generation">本次授权 {{status.generation}}</p>
            <p>每 {{label(status.intervalSeconds)}} 检查所选会话，条件不合时保持沉默。</p>
            <div class="life-row">
              <template v-for="(item,index) in included" :key="status.rooms[index]">
                <button v-if="item" :disabled="writing" :data-auto-room="item.id" @click="emit('room',item.id)">
                  {{item.group?'群聊':'私聊'}} · {{item.name}}
                </button>
                <span v-else>原会话已不可见</span>
              </template>
            </div>
          </template>
          <template v-else>
            <fieldset class="life-fields" :disabled="!selectable">
              <legend>允许自动发言的会话 <small v-if="choices.length>1">已选 {{rooms.length}} 个，最多 64 个</small></legend>
              <p v-if="!choices.length">暂无可用会话。先在这个分支建立私聊或群聊。</p>
              <label v-for="item in choices" :key="item.id" class="life-check">
                <input data-auto="room" type="checkbox" :value="item.id" :disabled="!!item.reason || rooms.length>=64 && !rooms.includes(item.id)"
                  :aria-label="item.name" v-model="rooms">
                <span>{{item.group?'群聊':'私聊'}} · {{item.name}}
                  <small>{{item.reason || '每日最多 '+item.limit+' 条'}}</small>
                </span>
              </label>
              <label>检查间隔
                <select data-auto="interval" aria-label="检查间隔" v-model.number="seconds">
                  <option v-for="n in intervals" :value="n" :key="n">{{label(n)}}</option>
                </select>
              </label>
            </fieldset>
          </template>
        </div>
        <div>
          <h4>模拟账本 · {{daily?.currency}}</h4>
          <div v-if="daily" data-auto="usage">
            <p>今日后台请求 {{daily.requests}} / {{daily.limit}} 次 · 主动消息已送达 {{daily.delivered}} 条</p>
            <p>今日已结算 {{status.daySpent}} · 预留 {{status.dayHeld}} · 限额 {{status.daily}}<br>
              本月已结算 {{status.monthSpent}} · 预留 {{status.monthHeld}} · 限额 {{status.monthly}}</p>
            <p v-if="daily.pending" class="privileged">今日 {{daily.pending}} 笔待核，请先核对原流水。</p>
            <p v-if="daily.requests>=daily.limit" class="privileged">今日后台次数已达上限。仍可手动聊天，另受日月预算限制。</p>
            <p class="life-hint">按本机日期统计，费用含前台模拟。检查时间不占请求次数，达限后本地作息继续。</p>
          </div>
          <p v-else role="alert">无法核对模拟用量，请查阅账本。</p>
          <button data-auto="budget" :disabled="writing" @click="emit('budget')">设置模拟预算</button>
        </div>
      </div>
      <div class="life-review">
        <p v-if="!granted">首次使用时先运行「现实时间」时钟，为人物保存近期关注、长期目标或持续事项。勾选会话并开启后，可在聊天中查看新消息。没有动机、忙碌或冷却中都可能保持沉默。</p>
        <div v-if="!granted" class="life-row">
          <button :disabled="writing" @click="emit('tab','schedule')">设置人物动机</button>
          <button :disabled="writing" @click="emit('tab','settings')">检查会话偏好</button>
        </div>
        <p>只在本次运行中有效。关窗到托盘后仍可发言，消息会保存在所选会话中。随时可在这里暂停或撤销，已送达的消息和用量保留。</p>
        <p class="life-hint">自动互动暂停时，分支时钟仍可运行。完全退出、系统休眠、切换后台分支或修改模型与预算后需重新授权。</p>
        <template v-if="!granted || paused">
          <label class="life-check">
            <input data-auto="confirm" type="checkbox" v-model="confirmed" :disabled="!permitted">我同意本次本地模拟
          </label>
          <button v-if="paused" class="primary" data-auto="resume" :disabled="!permitted || !confirmed" @click="change('resume')">恢复自动互动</button>
          <button v-else class="primary" data-auto="start" :disabled="!permitted || !confirmed" @click="change('start')">开启自动互动</button>
        </template>
      </div>
    </template>
    <p v-else>正在核对本地模拟授权与账本…</p>
  </section>
</template>

<style scoped>
.automatic h3 {margin:0}
.automatic [data-state=running] {color:var(--good)}
.automatic :is([data-state=invalid],[data-state=limited],[data-state=pending]) {color:var(--warn)}
.automatic .life-pair {margin-top:14px;padding-top:16px;border-top:1px solid var(--line)}
.automatic fieldset legend {padding:0}
.automatic .life-check {min-height:32px}
.automatic small {display:inline-block;margin-left:6px}
.automatic [data-auto=usage] {font-variant-numeric:tabular-nums}
.automatic [data-auto=interval] {width:100%}
</style>
