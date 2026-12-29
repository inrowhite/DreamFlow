<script setup lang="ts">
import {computed,nextTick,reactive,ref} from 'vue'
import {X,UserRound,Check,ArrowRight} from '@lucide/vue'
import {api,connected} from './service'

type World={id:string;name:string;archived:boolean;branches:{id:string;name:string}[]}
type Candidate={source:string|null;kind:'identity'|'existing'|'place'|'prototype';name:string;edition:number;avatar:string|null}
type Plan={me:Candidate;candidates:Candidate[];stamp:string;cover:string|null;environment:string;worldId:string;branchId:string|null;world:string;branch:string}
type Pick={source:string|null;label:string;medium:string;motive:string;showArt:boolean}
const emit=defineEmits<{created:[id:string];people:[];worlds:[]}>()
const dialog=ref<HTMLDialogElement>(),body=ref<HTMLElement>()
const worlds=ref<World[]>([]),world=ref(''),branch=ref(''),plan=ref<Plan>()
const available=computed(()=>worlds.value.filter(w=>!w.archived))
const branches=computed(()=>available.value.find(w=>w.id===world.value)?.branches??[])
const error=ref(''),busy=ref(false),step=ref(1),stale=ref(false)
const fields=reactive({label:'',origin:'',rules:''}),cover=ref(false)
const picked=ref<Pick[]>([]),me=ref<Pick>()
const all=computed(()=>me.value?[me.value,...picked.value]:[])
const valid=computed(()=>plan.value && picked.value.length>=2 && fields.label.trim() && fields.origin.trim() &&
  all.value.every(m=>m.label.trim() && m.medium.trim() && m.motive.trim()))
const names={existing:'沿用实例',place:'新建实例',prototype:'新建世界版本和实例',identity:'建立分支身份'}
const pending=ref<ReturnType<typeof command>>()
function pick(c:Candidate,mine=false):Pick{
  return {source:c.source,label:mine?c.name:'',medium:'文字',motive:mine?'发起交流':'',showArt:false}
}
function candidate(m:Pick){
  return m===me.value?plan.value!.me:plan.value!.candidates.find(c=>c.source===m.source)!
}
function toggle(c:Candidate){
  const i=picked.value.findIndex(m=>m.source===c.source)
  if(i<0)picked.value.push(pick(c))
  else picked.value.splice(i,1)
}
function go(n:number){
  step.value=n
  if(body.value)body.value.scrollTop=0
}
async function load(recheck=false){
  busy.value=true
  error.value=''
  stale.value=false
  const previous=plan.value
  plan.value=undefined
  go(1)
  try{
    if(!world.value || recheck){
      worlds.value=await api('groups/worlds')
      if(!available.value.some(w=>w.id===world.value))world.value=available.value[0]?.id??''
    }
    if(!world.value)return
    if(!branches.value.some(b=>b.id===branch.value))branch.value=branches.value[0]?.id??''
    const next:Plan=await api('groups/plan?world='+world.value+(branch.value?'&branch='+branch.value:''))
    const same=previous?.worldId===next.worldId && previous.branchId===next.branchId
    if(!same || previous?.cover!==next.cover)cover.value=false
    picked.value=same?picked.value.filter(p=>next.candidates.some(c=>c.source===p.source)):[]
    if(!same || !me.value || me.value.source!==next.me.source)me.value=pick(next.me,true)
    if(recheck)for(const p of all.value)p.showArt=false
    plan.value=next
  }catch(e){error.value=(e as Error).message;stale.value=true}
  finally{busy.value=false}
}
async function open(){
  if(dialog.value?.open)return
  if(pending.value){dialog.value?.showModal();return}
  Object.assign(fields,{label:'',origin:'',rules:''})
  world.value=branch.value=''
  picked.value=[]
  plan.value=me.value=undefined
  cover.value=false
  dialog.value?.showModal()
  await load()
}
defineExpose({open})
function command(){
  const p=plan.value!
  return {operationId:crypto.randomUUID(),intent:crypto.randomUUID(),worldId:p.worldId,branchId:p.branchId,
    stamp:p.stamp,...fields,cover:cover.value?p.cover:null,me:{...me.value!},members:picked.value.map(m=>({...m}))}
}
const retry=ref(false)
async function submit(repeat=false){
  if(busy.value || !valid.value || !connected.value || stale.value)return
  busy.value=true
  error.value=''
  const checking=!!pending.value && !repeat
  const cmd=pending.value??=command()
  retry.value=false
  try{
    const result=await api(checking?'groups/open-status':'groups/open',cmd)
    if(!result.id){
      retry.value=result.state==='unknown'
      error.value='暂未查到结果，可继续核对或按原操作重试。'
      return
    }
    pending.value=undefined
    dialog.value?.close()
    emit('created',result.id)
  }catch(e){
    if((e as {status?:number}).status===400){
      pending.value=undefined
      stale.value=true
      error.value=(e as Error).message
    }else error.value='创建结果未知，请核对建群。核对不会重复创建。'
  }finally{busy.value=false}
}
function leave(){if(!busy.value)dialog.value?.close()}
async function next(){
  go(step.value+1)
  await nextTick()
  if(step.value===2)body.value?.querySelector('input')?.focus()
}
</script>
<template>
  <dialog class="chat-sheet new-group" ref="dialog" @cancel.prevent="leave" aria-label="新建群聊">
    <header><h2>新建群聊</h2><small>{{step}} / 3　{{['选择人物','群与成员','确认建群'][step-1]}}</small>
      <button aria-label="取消建群" :disabled="busy || !!pending" @click="leave"><X/></button></header>
    <div class="sheet-body" ref="body">
      <template v-if="step===1">
        <div class="group-grid" v-if="available.length">
          <label>来源世界<select data-group-world v-model="world" :disabled="busy" @change="branch='';load()">
            <option v-for="w in available" :key="w.id" :value="w.id">{{w.name}} · {{w.id.slice(0,6)}}</option></select></label>
          <label>生活分支<select data-group-branch v-model="branch" :disabled="busy || !branches.length" @change="load()">
            <option v-if="!branches.length" value="">确认时建立首个生活分支</option>
            <option v-for="b in branches" :key="b.id" :value="b.id">{{b.name}}</option></select></label>
        </div>
        <p v-if="busy">正在核对身份和生活环境…</p>
        <template v-else-if="!plan">
          <p>{{worlds.some(w=>w.archived)?'请恢复已归档的普通世界，或新建一个世界。':'先创建一个普通世界，再邀请两位人物。'}}</p>
          <button class="primary" data-group-worlds @click="leave();emit('worlds')">前往我的世界<ArrowRight/></button>
        </template>
        <template v-else>
          <button v-if="worlds.some(w=>w.archived)" @click="leave();emit('worlds')">找不到已归档的世界？前往世界页恢复</button>
          <p>我的身份 · {{plan.me.name}}　{{names[plan.me.kind]}}　｜　{{plan.environment}}</p>
          <small>{{branch?'从当前进度开始。沿用实例会延续经历，私聊和其他群的记录各自保留。':'首次建群会建立生活分支和我的身份。'}}新实例从所选稿开始，不带入其他经历。</small>
          <h3>邀请人物 <small>已选 {{picked.length}} 位，至少两位</small></h3>
          <button type="button" v-for="c in plan.candidates" :key="c.source!" data-invite class="invite"
            :aria-pressed="picked.some(p=>p.source===c.source)" @click="toggle(c)">
            <span class="face"><img v-if="c.avatar" alt="" :src="'/api/images/'+c.avatar+'?small=true'"><UserRound v-else/></span>
            <span>{{c.name}} <small>· {{c.source?.slice(0,6)}}</small><br><small>{{names[c.kind]}} · 第 {{c.edition}} 稿</small></span>
            <Check v-if="picked.some(p=>p.source===c.source)"/>
          </button>
          <p v-if="plan.candidates.length<2">人物不足。到角色图鉴手动创建角色，或为这个世界添加人物版本。</p>
          <button v-if="plan.candidates.length<2" @click="leave();emit('people')">前往角色图鉴<ArrowRight/></button>
        </template>
      </template>
      <template v-else-if="step===2 && plan">
        <label>群名<input data-group-name maxlength="80" v-model="fields.label" placeholder="例如，听雨阁"></label>
        <label>群缘起<textarea rows="2" data-group-origin maxlength="2000" v-model="fields.origin" placeholder="大家为什么聚在这里？"></textarea></label>
        <label>交流限制（选填）<textarea rows="1" maxlength="1000" v-model="fields.rules" placeholder="例如，只传文字"></textarea></label>
        <label v-if="plan.cover" class="row"><input type="checkbox" v-model="cover"><img alt="" :src="'/api/images/'+plan.cover+'?small=true'">用当前世界封面</label>
        <p>群名、缘起、限制、称呼、媒介和勾选的图片在群内可见。加入动机只供作者查看。</p>
        <section v-for="(m,i) in all" :key="i" class="pick">
          <strong>{{i===0?'我的身份 · ':''}}{{candidate(m).name}}</strong> <small>{{m.source?.slice(0,6)}} · {{names[candidate(m).kind]}}</small>
          <label v-if="candidate(m).avatar" class="row"><input type="checkbox" v-model="m.showArt"><img alt="" :src="'/api/images/'+candidate(m).avatar+'?small=true'">展示此头像</label>
          <div class="group-grid">
            <label>群内称呼<input data-group-label maxlength="80" v-model="m.label" placeholder="确认可见的称呼"></label>
            <label>媒介<input data-group-medium maxlength="80" v-model="m.medium"></label>
          </div>
          <label>加入动机 · 仅作者<input data-group-motive maxlength="1000" v-model="m.motive" placeholder="为什么愿意加入？"></label>
        </section>
      </template>
      <template v-else-if="plan">
        <h2>{{fields.label}}</h2>
        <p>{{plan.world}} · {{plan.branch}} · {{plan.environment}}</p>
        <p>{{fields.origin}}</p><p v-if="fields.rules">交流限制 · {{fields.rules}}</p>
        <label class="row" v-if="cover"><img alt="群封面预览" :src="'/api/images/'+plan.cover+'?small=true'">使用当前世界封面</label>
        <small>{{cover?'已确认封面':'使用默认封面'}} · {{branch?'从当前生活进度开始':'建立生活分支和我的身份'}}</small>
        <div v-for="(m,i) in all" :key="i" class="row review-pick">
          <span class="face"><img v-if="m.showArt" alt="" :src="'/api/images/'+candidate(m).avatar+'?small=true'"><UserRound v-else/></span>
          <span>{{m.label}} · {{m.medium}}<br><small>{{candidate(m).name}} · {{m.source?.slice(0,6)}} {{names[candidate(m).kind]}}</small></span>
        </div>
        <p>建群不会切换后台分支。本人单发仅存本机，之后可手动邀请人物回应。在线请求须另行批准。</p>
      </template>
    </div>
    <p class="group-error" v-if="error" role="alert">{{error}}</p>
    <footer>
      <button :disabled="busy" @click="leave">{{pending?'稍后核对':'取消'}}</button>
      <button v-if="step>1 && !pending" :disabled="busy" @click="go(step-1)">上一步</button>
      <button v-if="stale" data-group-recheck :disabled="busy" class="primary" @click="load(true)">重新核对来源</button>
      <button data-group-next v-else-if="step<3" class="primary" :disabled="busy || (step===1?!plan || picked.length<2:!valid)" @click="next">下一步<ArrowRight/></button>
      <template v-else>
        <button v-if="retry" :disabled="busy || !connected" @click="submit(true)">按原操作重试</button>
        <button data-group-confirm class="primary" :disabled="busy || !connected" @click="submit()">{{busy?'确认中…':pending?'核对建群':'确认建群'}}</button>
      </template>
    </footer>
  </dialog>
</template>
