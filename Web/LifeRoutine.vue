<script setup lang="ts">
import {computed,ref} from 'vue'
import {days,fullTime,intensity,lifePreferences,period,type Actor,type Slot,type LifeAction,type ModelChoice} from './life'
import LifeModel from './LifeModel.vue'

const props=defineProps<{actor:Actor;story:string;models:ModelChoice[];paused:boolean}>()
const emit=defineEmits<{edit:[action:LifeAction];plan:[action:LifeAction]}>()
const original=lifePreferences(props.actor.profile)
const profile=ref({...original}),initial=blank()
const slot=ref({...initial}),online=ref(false),removing=ref('')
function blank():Slot{
  return {id:crypto.randomUUID(),kind:'work',date:null,start:'08:00',end:'12:00',place:'',activity:'',busy:1}
}
const dated=computed(()=>['date','temporary'].includes(slot.value.kind))
const editing=computed(()=>props.actor.slots.some(s=>s.id===slot.value.id))
const changedSlot=computed(()=>JSON.stringify(slot.value)!==JSON.stringify(props.actor.slots.find(s=>s.id===slot.value.id) ?? initial))
const changedProfile=computed(()=>JSON.stringify(profile.value)!==JSON.stringify(original))
const dirty=computed(()=>changedSlot.value || changedProfile.value)
const fields=computed(()=>{
  const p=profile.value,s=slot.value
  const text:Record<string,string>={}
  if(changedProfile.value)Object.assign(text,{
    近期关注:p.focus,长期目标:p.goal,持续事项:p.ongoing,临时情绪:p.mood,失效时刻:p.until??'',
    偏好渠道:p.preference,主动性:String(p.initiative),分享欲:String(p.sharing),回复速度:String(p.replySpeed),
    接话倾向:String(p.tone),陌生人接受度:String(p.openness),消息长度:String(p.length),
    专属模型:p.model?p.model.model+' / '+p.model.provider:'继承'
  })
  if(changedSlot.value)Object.assign(text,{活动:s.activity,地点:s.place,日期:s.date??'',类型:days[s.kind],
    开始:s.start,结束:s.end,忙碌度:String(s.busy)})
  return text
})
defineExpose({dirty,fields})
const invalid=computed(()=>{
  const s=slot.value
  if(!/^(?:[01]\d|2[0-3]):[0-5]\d$/.test(s.start) || !/^(?:(?:[01]\d|2[0-3]):[0-5]\d|24:00)$/.test(s.end)
     || s.start>=s.end)return '请输入有效时段，跨午夜的安排请分成两段。'
  if(dated.value && !s.date)return '请选择故事日期。'
  if(!s.activity.trim())return '请填写活动。'
  if(s.activity.length>80 || s.place.length>80)return '活动与地点各限 80 字符。'
  return ''
})
function save(){
  if(invalid.value || changedProfile.value)return
  emit('edit',{action:'slots',actorId:props.actor.id,slots:[...props.actor.slots.filter(s=>s.id!==slot.value.id),
    {...slot.value,date:dated.value?slot.value.date:null}]})
}
function remove(id:string){
  if(dirty.value)return
  if(removing.value!==id){removing.value=id;return}
  emit('edit',{action:'slots',actorId:props.actor.id,slots:props.actor.slots.filter(s=>s.id!==id)})
}
function saveProfile(){
  if(changedSlot.value)return
  const p=profile.value
  emit('edit',{action:'profile',actorId:props.actor.id,profile:{...p,until:p.until?fullTime(p.until):null}})
}
</script>
<template>
  <div class="life-pair">
    <fieldset class="life-fields" :disabled="changedProfile" @input="removing=''">
      <h3>{{actor.name}} · {{editing?'调整时段':'添加时段'}}</h3>
      <p>临时安排优先，其次是指定日期，最后沿用当日模板。日常检查在本机完成。</p>
      <div class="life-pair">
        <label>安排类型<select data-life="day" v-model="slot.kind">
          <option v-for="(value,key) in days" :key="key" :value="key">{{value}}</option>
        </select></label>
        <label v-if="dated">故事日期<input data-life="date" type="date" v-model="slot.date"></label>
        <label>忙碌度<select data-life="busy" v-model.number="slot.busy">
          <option v-for="(label,n) in intensity" :key="n" :value="n">{{label}}</option>
        </select></label>
      </div>
      <div class="life-pair">
        <label>开始<input data-life="start" type="time" v-model="slot.start"></label>
        <label>结束（最晚 24:00）<input data-life="end" v-model="slot.end" placeholder="18:00"></label>
      </div>
      <label>活动<input data-life="task" v-model="slot.activity" placeholder="整理药箱"></label>
      <label>地点<input data-life="place" v-model="slot.place" placeholder="石桥"></label>
      <p class="life-hint" v-if="invalid">{{invalid}}</p>
      <div class="life-row">
        <button class="primary" data-life="save-slot" :disabled="!!invalid" @click="save">{{editing?'保存修改':'添加并保存'}}</button>
        <button v-if="editing || changedSlot" @click="slot={...initial}">取消修改</button>
      </div>
      <article>
        <h4>一次性生成模板</h4>
        <p>先查看本次请求，返回的作息候选需另行采纳。</p>
        <label>生成方式<select v-model="online" data-life="method">
          <option :value="false">本地模拟</option><option :value="true">在线服务 · 可能收费</option>
        </select></label>
        <button data-life="suggest" :disabled="paused || dirty" @click="emit('plan',{action:'schedule',actorId:actor.id,online})">预览作息请求</button>
      </article>
    </fieldset>
    <div>
      <h3>已保存的安排 · {{actor.slots.length}} / 128</h3>
      <p v-if="dirty" class="privileged">请先保存或取消{{changedSlot?'时段':'人物状态'}}修改，再切换编辑对象或生成作息。</p>
      <p v-if="!actor.slots.length">未安排的时段由人物自由支配。</p>
      <article v-for="s in actor.slots" :key="s.id" :data-life-slot="s.id">
        <time>{{period(s)}}</time>
        <p>{{s.activity}} · {{s.place || '地点未定'}} · 忙碌度{{intensity[s.busy]}}</p>
        <div class="life-row">
          <button :disabled="dirty" @click="slot={...s};removing=''">调整</button>
          <button :disabled="dirty" @click="remove(s.id)">{{removing===s.id?'确认移除该时段':'移除'}}</button>
          <button v-if="removing===s.id" @click="removing=''">保留</button>
        </div>
      </article>
    </div>
  </div>
  <h3>人物状态与社交倾向</h3>
  <p v-if="changedSlot" class="privileged">上方有未保存的时段，请先保存或取消修改。</p>
  <fieldset class="life-fields" :disabled="changedSlot" @input="removing=''">
  <div class="life-pair">
    <label>临时情绪<input data-life="mood" v-model="profile.mood" placeholder="如 忐忑"></label>
    <label>失效时刻（故事时间，可留空）<input data-life="until" type="datetime-local" step="1" :min="story" v-model="profile.until"></label>
    <label>近期关注<textarea data-life="focus" v-model="profile.focus"/></label>
    <label>长期目标<textarea data-life="goal" v-model="profile.goal"/></label>
    <label>持续事项<textarea data-life="ongoing" v-model="profile.ongoing"/></label>
    <label>偏好渠道<select v-model="profile.preference" data-life="preference">
      <option value="any">不限</option><option value="private">私聊</option><option value="group">群聊</option>
    </select></label>
    <label>主动性<select v-model.number="profile.initiative" data-life="initiative">
      <option v-for="(value,k) in intensity" :key="k" :value="k">{{value}}</option>
    </select></label>
    <label>分享欲<select v-model.number="profile.sharing" data-life="sharing">
      <option v-for="(value,k) in intensity" :key="k" :value="k">{{value}}</option>
    </select></label>
    <label>回复速度<select v-model.number="profile.replySpeed" data-life="reply-speed">
      <option v-for="(value,k) in ['慢','适中','快']" :key="k" :value="k">{{value}}</option>
    </select></label>
    <label>接话倾向<select v-model.number="profile.tone" data-life="tone">
      <option v-for="(value,k) in intensity" :key="k" :value="k">{{value}}</option>
    </select></label>
    <label>陌生人接受度<select v-model.number="profile.openness" data-life="openness">
      <option v-for="(value,k) in intensity" :key="k" :value="k">{{value}}</option>
    </select></label>
    <label>消息长度<select v-model.number="profile.length" data-life="length">
      <option v-for="(value,k) in ['简短','适中','较长']" :key="k" :value="k">{{value}}</option>
    </select></label>
    <LifeModel v-model="profile.model" :models="models" label="人物专属模型"/>
  </div>
  <p class="life-hint">临时情绪最多 80 字符，其他文本各限 500 字符。指定专属模型也会影响同一实例的聊天。修改设置不会发出请求。</p>
  <div class="life-row">
    <button class="primary" data-life="save-profile" @click="saveProfile">保存人物状态与偏好</button>
    <button v-if="changedProfile" @click="profile={...original}">取消修改</button>
  </div>
  </fieldset>
</template>
