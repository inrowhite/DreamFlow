<script setup lang="ts">
import {computed,ref,watch} from 'vue'
import {activityActions,fullTime,person,stampTime,type Actor,type LifeAction,type LifeItem,type LifeView} from './life'
const props=defineProps<{view:LifeView;viewer:string;actor?:Actor;activity:boolean}>()
const emit=defineEmits<{event:[action:LifeAction]}>()
const kindNames:Record<string,string>={daily:'日常',weather:'环境变化',meeting:'线下偶遇',private:'私下交流摘要',
  romance:'正式恋爱',breakup:'分手',resign:'辞职',move:'搬家',death:'死亡',leave:'永久离开',other:'其他重大决定'}
const stateNames:Record<string,string>={occurred:'已发生',review:'待事前审批',declined:'已拒绝',planned:'未来约定',due:'待选择',
  active:'沉浸式进行中',cancelled:'已取消',expired:'已过期'}
const actions:Record<string,string>={approve:'批准这次变化',reject:'拒绝',cancel:'取消约定',reschedule:'改期',notify:'通知冲突',
  enter:'进入沉浸式聊天',act:'以本人发言',finish:'结束并结算',summary:'生成活动摘要',share:'转述原文',feel:'记录个人感受'}
const kind=ref('daily'),place=ref(''),story=ref(''),text=ref(''),shareable=ref(false),explicit=ref(false)
const people=ref(props.actor?[props.actor.id]:[])
const author=computed(()=>props.viewer==='author' && props.view.author)
const common=computed(()=>['daily','meeting','weather'].includes(kind.value))
const choice=computed(()=>!props.activity && ['resign','move','death','leave','other'].includes(kind.value))
const identities=computed(()=>[props.view.userId,...props.view.actors.map(a=>a.id)])
const participants=computed(()=>identities.value.filter(id=>id!==props.view.userId || props.activity || choice.value && explicit.value))
const search=ref(''),filter=ref('all')
const items=computed(()=>props.view.events.items.filter(i=>
  (props.activity?i.kind==='activity':i.kind!=='activity' || i.state==='occurred') &&
  (filter.value==='all' || i.state===filter.value) &&
  [i.text,i.place,...i.personal.map(p=>p.feeling)].join(' ').toLowerCase().includes(search.value.trim().toLowerCase())))
const invalid=computed(()=>{
  if(props.view.paused && !props.activity)return '时钟暂停中，请恢复后再模拟事件。'
  if(props.activity && (!story.value || !place.value.trim()))return '请填写故事时间和地点。'
  if((props.activity || !common.value) && !text.value.trim())return '请填写具体内容。'
  if(!people.value.length)return '请选择参与者。'
  if(props.activity || kind.value==='meeting')return people.value.length<2?'请至少选择两名参与者。':''
  if(['romance','breakup','private'].includes(kind.value))return people.value.length===2?'':'请选择两名参与者。'
  return people.value.length===1?'':'请选择一名参与者。'
})
function create(){
  if(invalid.value || !author.value)return
  const shared={people:people.value,place:place.value,text:text.value}
  emit('event',props.activity?{...shared,action:'plan',story:fullTime(story.value)}
    :{...shared,action:choice.value && explicit.value?'choice':'simulate',kind:kind.value,public:common.value && shareable.value})
}
const selected=ref(''),action=ref(''),value=ref(''),from=ref(''),to=ref('')
const outcomes={observe:'一起观察周围',assist:'搭手整理物品',rest:'结伴休息'}
const outcome=ref<keyof typeof outcomes|''>(''),checked=ref(false),revision=ref('')
watch(outcome,()=>{checked.value=false},{flush:'sync'})
const validAction=computed(()=>action.value!=='act' || (outcome.value ?
  Object.hasOwn(outcomes,outcome.value) && checked.value : !!value.value.trim()))
const composeDirty=computed(()=>!!(text.value || story.value || place.value || kind.value!=='daily' ||
  shareable.value || explicit.value || JSON.stringify(people.value)!==JSON.stringify(props.actor?[props.actor.id]:[])))
const actionDirty=computed(()=>!!(selected.value && (value.value || to.value || outcome.value ||
  from.value!==(props.view.events.items.find(i=>i.id===selected.value)?.people[0]??''))))
const dirty=computed(()=>composeDirty.value || actionDirty.value)
const fields=computed(()=>{
  const fields:Record<string,string>={}
  if(composeDirty.value)Object.assign(fields,{类别:props.activity?'约定':kindNames[kind.value],
    内容:text.value,地点:place.value,时间:story.value,参与者:people.value.join('、')})
  if(actionDirty.value)Object.assign(fields,{来源事件:selected.value,操作:actions[action.value],
    输入:value.value,当事人:from.value,接收人:to.value})
  if(actionDirty.value && action.value==='act' && outcome.value)fields.公开行动=outcomes[outcome.value]
  return fields
})
defineExpose({dirty,fields})
function permitted(i:LifeItem){
  return i.allowed.filter(a=>actions[a] && (author.value || props.viewer==='me' && activityActions.includes(a)))
}
function review(item:LifeItem,key:string){
  if(!permitted(item).includes(key) || composeDirty.value || actionDirty.value)return
  selected.value=item.id
  revision.value=item.revision
  action.value=key
  outcome.value=''
  checked.value=false
  value.value=to.value=''
  from.value=item.people[0] ?? ''
}
function accept(i:LifeItem){
  const key=action.value
  if(selected.value!==i.id || revision.value!==i.revision || !permitted(i).includes(key) || !validAction.value)return
  const cmd:LifeAction={id:i.id,revision:i.revision,action:key}
  if(key==='act' && outcome.value)cmd.outcome=outcome.value
  if(key==='act' && value.value.trim() || key==='share' || key==='feel')cmd.text=value.value
  if(['share','feel'].includes(key))cmd.actor=from.value
  if(key==='share')cmd.viewer=to.value
  if(key==='reschedule')cmd.story=fullTime(value.value)
  emit('event',cmd)
}
</script>

<template>
  <div class="life-pair" :class="{readonly:!author}">
    <fieldset class="life-fields" v-if="author" :disabled="!!selected">
      <h3>{{activity?'新建约定':'模拟生活事件'}}</h3>
      <template v-if="activity">
        <label>故事时间<input data-life="plan-time" type="datetime-local" v-model="story" step="1"></label>
        <p>可安排未来的活动，每次占用一小时。到期后需选择参加方式，未选择时保留待办。</p>
      </template>
      <template v-else>
        <label>事件类别<select v-model="kind" data-life="event-kind" @change="explicit=false;people=actor?[actor.id]:[]">
          <option v-for="(name,key) in kindNames" :key="key" :value="key">{{name}}</option>
        </select></label>
        <p v-if="kind==='meeting'">需在同一环境，且当前作息地点相同。</p>
        <p v-if="kind==='private'">请选择同一环境内已有关系的两人。仅记录交流摘要，不生成逐句对话。</p>
        <p v-else-if="!common">重大变化先进入审批，批准前不会写成事实。</p>
        <label v-if="choice" class="life-check"><input type="checkbox" v-model="explicit" @change="people=[]">
          由我直接决定（仅限本人或已接管的人物，将立即生效）</label>
      </template>
      <h4>参与者</h4>
      <div class="life-row">
        <label v-for="id in participants" :key="id" class="life-check">
          <input type="checkbox" :data-life-person="id" :value="id" v-model="people">{{person(view,id)}}
        </label>
      </div>
      <label>地点{{activity?'':'（可选）'}}<input data-life="event-place" v-model="place"></label>
      <label>{{activity?'约定内容':'事件说明'}}{{!activity && common?'（可选）':''}}
        <textarea data-life="event-text" v-model="text" rows="3"/>
      </label>
      <label v-if="!activity && common" class="life-check">
        <input type="checkbox" data-life="shareable" v-model="shareable">允许在本机转述所选原文
      </label>
      <p v-if="invalid" class="life-hint">{{invalid}}</p>
      <button class="primary" :data-life="activity?'plan':'simulate'" :disabled="!!invalid" @click="create">
        {{activity?'保存约定':choice && explicit?'确认直接生效':common || kind==='private'?'模拟生活事件':'提交事前审批'}}
      </button>
    </fieldset>
    <div>
      <h3>{{activity?'约定与活动':'事件与近期记忆'}}</h3>
      <p v-if="activity && view.pending">待办 {{view.pending}} 项。进入后关闭窗口不会结算。</p>
      <div class="life-row">
        <input type="search" v-model="search" placeholder="搜索当前可见的内容" data-life="search" aria-label="搜索可见内容">
        <select v-if="viewer!=='observer'" v-model="filter" aria-label="状态筛选">
          <option value="all">全部状态</option>
          <option v-for="(name,key) in stateNames" :key="key" :value="key">{{name}}</option>
        </select>
      </div>
      <p v-if="!items.length">{{search || filter!=='all'?'没有匹配项。':'当前没有可见记录。'}}</p>
      <article v-for="i in items" :key="i.id" :data-life-item="i.id">
        <h4>{{kindNames[i.kind] || (i.kind==='heard'?'转述':'活动')}} · {{stateNames[i.state]}}</h4>
        <time>{{stampTime(i.story)}}　{{i.place}}</time>
        <p v-if="i.people.length">{{i.people.map(id=>person(view,id)).join('、')}}</p>
        <p>{{i.text}}</p>
        <p v-if="i.conflict" class="privileged">时间或作息发生冲突，请核对。</p>
        <p v-if="i.notified">已标记本地提醒。</p>
        <p v-for="p in i.personal" :key="p.actor">{{person(view,p.actor)}} · {{p.feeling}}</p>
        <p v-for="(line,n) in i.scene" :key="n">{{line}}</p>
        <div class="life-row">
          <button v-for="key in permitted(i)" :key="key" :disabled="dirty" :data-life-action="key" @click="review(i,key)">{{actions[key]}}</button>
        </div>
        <div v-if="selected===i.id" class="life-review">
          <h4>{{actions[action]}} · {{view.branch}}</h4>
          <p v-if="action==='approve'">本次批准只对上方人物与这次变化有效，批准后写入经历。</p>
          <p v-if="action==='summary' || action==='finish'">确认后结算这次活动，不能重复参加。</p>
          <label v-if="action==='reschedule'">新的故事时间<input type="datetime-local" step="1" v-model="value"></label>
          <label v-if="action==='feel' || action==='share'">当事人
            <select v-model="from"><option v-for="id in i.people" :key="id" :value="id">{{person(view,id)}}</option></select>
          </label>
          <label v-if="action==='share'">转述给
            <select v-model="to"><option value="" disabled>选择新知情人</option>
              <option v-for="id in identities.filter(x=>!i.people.includes(x))" :key="id" :value="id">{{person(view,id)}}</option>
            </select>
          </label>
          <label v-if="['act','feel','share'].includes(action)">{{action==='share'?'逐字填写连续原文':action==='feel'?'感受':'本人行动（私有，不写入共同结果）'}}
            <textarea data-life="action-text" v-model="value"/>
          </label>
          <template v-if="action==='act'">
            <label>公开行动（可单独选择）
              <select data-life="outcome" v-model="outcome">
                <option value="">不添加公开行动</option>
                <option v-for="(name,key) in outcomes" :key="key" :value="key">{{name}}</option>
              </select>
            </label>
            <label v-if="outcome" class="life-check">
              <input type="checkbox" data-life="public-outcome" v-model="checked">
              我确认把「{{outcomes[outcome]}}」记入本次活动参与者的共同结果
            </label>
          </template>
          <div class="life-row">
            <button @click="selected='';value=to=from=outcome='';checked=false">{{actionDirty?'放弃本次填写并返回':'返回'}}</button>
            <button class="primary" data-life="apply" :disabled="!validAction" @click="accept(i)">{{action==='act'?'记录本次行动':'确认'+actions[action]}}</button>
          </div>
        </div>
      </article>
    </div>
  </div>
</template>
