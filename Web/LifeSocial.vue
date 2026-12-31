<script setup lang="ts">
import {computed,ref} from 'vue'
import {chooseSpeaker,person,validDaily,type Actor,type LifeAction,type LifeView,type ModelChoice,type Policy} from './life'
import LifeModel from './LifeModel.vue'
const props=defineProps<{view:LifeView;actor?:Actor;models:ModelChoice[];settings:boolean}>()
const emit=defineEmits<{edit:[action:LifeAction];plan:[action:LifeAction];room:[id:string]}>()
const pick=ref(false)
const rooms=computed(()=>props.view.rooms.filter(r=>pick.value || !props.actor || r.actors.includes(props.actor.id)))
const channel=ref(''),online=ref(false)
const director=ref(props.view.director),actorModel=ref(props.view.actorModel)
const policy=ref<Required<Policy>>()
const baseline=ref('')
const policyDirty=computed(()=>!!policy.value && JSON.stringify(policy.value)!==baseline.value)
const modelsDirty=computed(()=>JSON.stringify([director.value,actorModel.value])!==JSON.stringify([props.view.director,props.view.actorModel]))
const dirty=computed(()=>props.settings && (policyDirty.value || modelsDirty.value))
const fields=computed(()=>{
  const text:Record<string,string>={}
  if(policyDirty.value && policy.value){
    const p=policy.value
    Object.assign(text,{会话:p.roomId,主动发言:p.enabled?'允许':'关闭',免打扰:p.quiet?'开':'关',
      节奏:p.pace==='mixed'?'混合':'即时',冷却分钟:String(p.cooldownMinutes),每日上限:String(p.limit)})
  }
  if(modelsDirty.value){
    const describe=(model:typeof director.value)=>model?model.model+' / '+model.provider:'继承'
    Object.assign(text,{世界导演:describe(director.value),世界演员:describe(actorModel.value)})
  }
  return text
})
defineExpose({dirty,fields})
const valid=computed(()=>!!policy.value && Number.isInteger(policy.value.limit) && policy.value.limit>=0 && policy.value.limit<=1000 &&
  Number.isInteger(policy.value.cooldownMinutes) && policy.value.cooldownMinutes>=0 && policy.value.cooldownMinutes<=1440)
const scales=[{label:'安静',cap:5},{label:'偶尔活跃',cap:20},{label:'日常',cap:60},{label:'热闹',cap:150},{label:'非常活跃',cap:300}]
function setRoom(id:string){
  const saved=props.view.policies.find(x=>x.roomId===id)
  policy.value=saved && {...saved,cooldownMinutes:saved.cooldownMinutes??15}
  baseline.value=JSON.stringify(policy.value)
}
setRoom(props.view.rooms[0]?.id ?? '')
function speak(){
  if(!props.actor || props.view.paused || channel.value && !rooms.value.some(r=>r.id===channel.value))return
  emit('plan',{action:'speak',actorId:pick.value?chooseSpeaker:props.actor.id,roomId:channel.value || null,online:online.value})
}
function save(){
  if(!valid.value || !policy.value || modelsDirty.value)return
  emit('edit',{action:'policy',policy:{...policy.value}})
}
</script>
<template>
  <template v-if="settings">
    <h3>今日用量 · 资料库合计</h3>
    <div class="life-pair">
      <article v-for="(day,key) in view.usage" :key="key">
        <h4>{{key==='simulation'?'本地模拟 · 不扣费':'在线账本'}}</h4>
        <template v-if="day && validDaily(day)">
          <p>后台请求 {{day.requests}} / {{day.limit}} 次 · 主动消息已送达 {{day.delivered}} 条</p>
          <p>已结算 {{day.settled}} {{day.currency}} · 待核 {{day.pending}} 笔</p>
          <p v-if="day.limit===0" class="privileged">后台请求上限为零。仍可手动聊天，另受日月费用限制。</p>
          <p v-else-if="day.requests>=day.limit" class="privileged">后台请求次数已达上限。仍可手动聊天，另受日月费用限制。</p>
        </template>
        <p v-else>用量暂不可核对，请查看账本。</p>
      </article>
    </div>
    <p>按现实日期统计，已结算金额含前台使用。后台次数或费用达限不会冻结时钟。日月额度在「设置」对应账本管理。</p>
    <p v-if="dirty" class="privileged">请先保存或取消{{policyDirty?'会话偏好':'世界模型'}}修改，再切换编辑对象。</p>
    <div class="life-pair">
      <fieldset class="life-fields" :disabled="modelsDirty">
        <h3>会话偏好</h3>
        <template v-if="policy">
          <label>会话<select data-life="policy-room" :disabled="policyDirty" :value="policy.roomId" @change="setRoom(($event.target as HTMLSelectElement).value)">
            <option v-for="r in view.rooms" :key="r.id" :value="r.id">{{r.group?'群聊':'私聊'}} · {{r.label}} · {{r.id.slice(0,6)}}</option>
          </select></label>
          <label class="life-check"><input type="checkbox" data-life="enabled" v-model="policy.enabled">允许主动发言</label>
          <label class="life-check"><input type="checkbox" data-life="quiet" v-model="policy.quiet">免打扰，仅停止本会话的主动发言</label>
          <label>回复节奏<select data-life="pace" v-model="policy.pace">
            <option value="mixed">混合</option><option value="instant">即时</option>
          </select></label>
          <p class="life-hint">混合节奏按人物偏好分时送达，即时仅去掉人为等待。</p>
          <label>主动发言冷却（0 至 1440 分钟）
            <input type="number" data-life="cooldown" min="0" max="1440" step="1" v-model.number="policy.cooldownMinutes">
          </label>
          <div class="life-row">
            <button v-for="s in scales" :key="s.cap" :data-life-cap="s.cap" :aria-pressed="policy.limit===s.cap"
              @click="policy.limit=s.cap">{{s.label}} · {{s.cap}}</button>
          </div>
          <label>每日主动消息上限（0 至 1000，可自定义）
            <input type="number" data-life="limit" min="0" max="1000" v-model.number="policy.limit">
          </label>
          <p>这是上限，不要求发满。允许主动发言后，还需在「自动互动」中单独授权。</p>
          <p v-if="!valid" role="alert">请填写有效的整数分钟和消息上限。</p>
          <div class="life-row">
            <button class="primary" data-life="save-policy" :disabled="!valid" @click="save">保存会话偏好</button>
            <button v-if="policyDirty" @click="setRoom(policy.roomId)">取消修改</button>
          </div>
        </template>
        <p v-else>暂无可用会话，请检查时钟、参与资格和在途回复。</p>
      </fieldset>
      <fieldset class="life-fields" :disabled="policyDirty">
        <h3>世界模型</h3>
        <LifeModel label="世界导演" v-model="director" :models="models"/>
        <LifeModel label="世界演员" v-model="actorModel" :models="models"/>
        <p>适用于「{{view.world}}」的分支。人物专属模型在「作息与状态」中设置。保存设置不会发出请求。</p>
        <div class="life-row">
          <button data-life="save-models" @click="emit('edit',{action:'models',director,actorModel})">保存世界模型</button>
          <button v-if="modelsDirty" @click="director=view.director;actorModel=view.actorModel">取消修改</button>
        </div>
      </fieldset>
    </div>
  </template>
  <template v-else-if="actor">
    <h3>{{pick?'由程序选择发言人':'让'+person(view,actor.id)+'尝试发言'}}</h3>
    <label class="life-check">
      <input type="checkbox" data-life="choose-speaker" v-model="pick" @change="channel=''">仅这一次，由程序选择合适的人物
    </label>
    <p><template v-if="!pick">{{actor.now.activity}} · 忙碌度{{['低','中','高'][actor.now.busy]}}。</template>
      根据作息、分享意愿与会话条件判断。没有合适的动机时保持沉默，不会因为你没回复就反复催促。</p>
    <div class="life-pair">
      <label>目标会话<select data-life="room" v-model="channel">
        <option value="">由程序选择私聊或群聊</option>
        <option v-for="r in rooms" :key="r.id" :value="r.id">{{r.group?'群聊':'私聊'}} · {{r.label}} · {{r.id.slice(0,6)}}</option>
      </select></label>
      <label>请求方式<select data-life="method" v-model="online">
        <option :value="false">本地模拟</option><option :value="true">在线服务 · 可能收费</option>
      </select></label>
    </div>
    <p v-if="view.paused" class="privileged">时钟已暂停，请先恢复。</p>
    <p v-else>先核对请求，确认后才会发送。不会替你发言。</p>
    <button data-life="speak" :disabled="view.paused" class="primary" @click="speak">尝试发言</button>
    <h3>可用会话</h3>
    <p v-if="!rooms.length">暂无可用会话，请检查成员资格与在途回复。</p>
    <div class="life-row">
      <button v-for="r in rooms" :key="r.id" :data-life-room="r.id" @click="emit('room',r.id)">
        查看{{r.group?'群聊':'私聊'}} · {{r.label}}
      </button>
    </div>
  </template>
</template>
