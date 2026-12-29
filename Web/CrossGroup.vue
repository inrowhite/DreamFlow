<script setup lang="ts">
import {computed,nextTick,ref} from 'vue'
import {Check,Globe,ArrowRight,X} from '@lucide/vue'
import {api,connected} from './service'

type Path='new'|'reuse'|'copy'
type Space={id:string;name:string;branches:{id:string;name:string}[]}
type Place={id:string;title:string;existing:boolean;cover:string|null}
type Source={id:string;name:string;edition:number;avatar:string|null;environment:string|null;existing:boolean;shared:string[]}
type Plan={path:Path;stamp:string;space:string;branch:string;branchId:string|null;worldId:string|null;mode:string;home:string|null
  shared:string[];cover:string|null;relations:number;grants:number;me:{source:string|null;name:string;avatar:string|null};people:Source[];places:Place[]}
type Seat={pick:{source:string|null;label:string;medium:string;motive:string;showArt:boolean};environment:string|null
  intro:{period:string;understanding:string;stay:string;attitude:string}}
const paths=[
  {id:'new',title:'新建跨界空间',hint:'从选定的人物稿开始。原作与原会话保持独立。'},
  {id:'reuse',title:'沿用已有空间与分支',hint:'继续同一人物的经历，保留这条分支的我。'},
  {id:'copy',title:'复制独立副本',hint:'以当前分支为起点，此后的修改互不影响。'}
] as const
const emit=defineEmits<{created:[id:string];worlds:[];people:[]}>()
const dialog=ref<HTMLDialogElement>(),body=ref<HTMLElement>(),step=ref(1)
const path=ref<Path>('new'),spaces=ref<Space[]>([]),branch=ref(''),plan=ref<Plan>()
const targets=computed(()=>spaces.value.flatMap(w=>w.branches.map(b=>({world:w.id,id:b.id,title:w.name+' · '+b.name}))))
const target=computed(()=>targets.value.find(b=>b.id===branch.value))
const name=ref(''),label=ref(''),origin=ref(''),rules=ref(''),mode=ref('remote'),cover=ref<string|null>(null)
const members=ref<Seat[]>([]),me=ref<Seat>(),busy=ref(false),error=ref(''),refresh=ref(false)
const review=ref<ReturnType<typeof command>>(),pending=ref(false)
const all=computed(()=>me.value?[me.value,...members.value]:[])
const selected=(s:Source)=>members.value.find(m=>m.pick.source===s.id)
const source=(m:Seat)=>plan.value?.people.find(s=>s.id===m.pick.source)
const place=(id:string|null)=>plan.value?.places.find(e=>e.id===id)?.title
const home=computed(()=>mode.value==='local'?'所属世界 · '+(place(me.value?.environment??null)??'请选环境'):
  mode.value==='remote'?'现实身份远程 · 只通过文字参与':'独立参与者 · 无本地环境')
const covers=computed(()=>plan.value?.places.filter(e=>e.cover && members.value.some(m=>m.environment===e.id))??[])
const named=computed(()=>plan.value && (path.value==='reuse' || name.value.trim()))
const ready=computed(()=>members.value.length>=2 && members.value.every(m=>m.environment) &&
  (mode.value!=='local' || me.value?.environment) && all.value.every(m=>m.pick.label.trim() && m.intro.period.trim()))
const valid=computed(()=>ready.value && label.value.trim() && origin.value.trim() &&
  all.value.every(m=>m.pick.medium.trim() && m.pick.motive.trim() && m.intro.understanding.trim() && m.intro.stay.trim() && m.intro.attitude.trim()))
function seat(id:string|null,title:string,environment:string|null,mine=false):Seat{
  return {pick:{source:id,label:title,medium:'文字',motive:mine?'发起交流':'收到陌生邀请',showArt:false},environment,
    intro:{period:mine?'本人':title,understanding:'只能收发文字',stay:'了解彼此的见闻',attitude:'先试探来意'}}
}
function toggle(s:Source){
  const prior=selected(s)
  if(prior)members.value=members.value.filter(m=>m!==prior)
  else members.value.push(seat(s.id,s.name,s.environment))
  if(cover.value!==plan.value?.cover && !covers.value.some(e=>e.cover===cover.value))cover.value=null
}
function go(n:number){
  step.value=n
  review.value=undefined
  error.value=''
  void nextTick(()=>{if(body.value){body.value.scrollTop=0;body.value.focus()}})
}
async function load(next:Path,renew=false){
  if(busy.value)return
  busy.value=true
  refresh.value=false
  const prior=plan.value
  if(path.value!==next){name.value='';cover.value=null}
  path.value=next
  plan.value=undefined
  go(1)
  try{
    if(renew){
      spaces.value=await api('groups/spaces')
      if(!target.value)branch.value=targets.value[0]?.id??''
    }
    const b=target.value
    if(next!=='new' && !b)return
    const p:Plan=await api('groups/cross?path='+next+(next==='new'?'':'&world='+b!.world+'&branch='+b!.id))
    const same=prior?.branchId===p.branchId && prior.path===p.path
    plan.value=p
    if(!same || !me.value || next==='reuse'){
      mode.value=p.mode
      me.value=same && me.value?{...me.value,environment:p.home}:seat(p.me.source,p.me.name,p.home,true)
    }
    if(me.value.environment && !place(me.value.environment))me.value.environment=null
    members.value=members.value.filter(m=>{
      const s=source(m)
      if(!s)return false
      m.environment=s.environment??(place(m.environment)?m.environment:null)
      return true
    })
    if(renew || !same){
      for(const m of all.value)m.pick.showArt=false
      cover.value=null
    }
    if(prior && renew)error.value='已更新来源。请核对保留的称呼、成员及环境，图片需重新选择。'
  }catch(e){error.value=(e as Error).message;refresh.value=true}
  finally{busy.value=false}
}
async function open(){
  if(dialog.value?.open)return
  dialog.value?.showModal()
  if(pending.value)return
  name.value=label.value=origin.value=rules.value=branch.value=''
  me.value=plan.value=undefined
  members.value=[]
  cover.value=null
  await load('new',true)
}
defineExpose({open})
function close(){if(!busy.value)dialog.value?.close()}
function seatTitle(m:Seat){
  const label=m.pick.label.trim(),period=m.intro.period.trim()
  const duplicate=members.value.some(x=>x.pick.source!==m.pick.source && x.environment===m.environment &&
    x.pick.label.trim()===label && x.intro.period.trim()===period)
  return label+(period===label?'':' · '+period)+(duplicate?' · '+m.pick.source?.slice(0,6):'')
}
function command(keys?:{operationId:string;intent:string}){
  const p=plan.value!
  return JSON.parse(JSON.stringify({operationId:keys?.operationId??crypto.randomUUID(),
    intent:keys?.intent??crypto.randomUUID(),path:p.path,worldId:p.worldId,
    branchId:p.branchId,stamp:p.stamp,name:name.value,label:label.value,origin:origin.value,rules:rules.value,mode:mode.value,
    cover:cover.value,me:me.value,members:members.value,proof:''})) as {operationId:string;intent:string;proof:string}
}
async function confirm(){
  if(!valid.value || busy.value || refresh.value || !connected.value)return
  busy.value=true
  error.value=''
  const cmd=review.value??command()
  try{
    if(!review.value){
      const {proof}=await api('groups/cross-preview',cmd)
      if(JSON.stringify(command(cmd))!==JSON.stringify(cmd)){
        error.value='内容已变化，请重新预览。'
        return
      }
      cmd.proof=proof
      review.value=cmd
      if(body.value)body.value.scrollTop=0
      return
    }
    const result=await api('groups/'+(pending.value?'cross-status':'cross-open'),cmd)
    if(result.state==='unknown'){
      pending.value=false
      error.value='尚无建群记录。可用原操作再次确认。'
      return
    }
    if(!result.id)throw new Error()
    pending.value=false
    dialog.value?.close()
    emit('created',result.id)
  }catch(e){
    if((e as {status?:number}).status===400){
      pending.value=false
      refresh.value=true
      error.value=(e as Error).message
    }else if(review.value){
      pending.value=true
      error.value='尚未确认是否建群。请核对原操作，勿重复新建。'
    }else error.value='暂时无法预览，请重试。'
  }finally{busy.value=false}
}
</script>

<template>
  <dialog ref="dialog" class="chat-sheet new-group cross-group" aria-label="跨界建群" @cancel.prevent="close">
    <header><h2>跨界建群</h2><small>{{step}} / 3　{{['选择经历','人物与我','缘起与媒介'][step-1]}}</small>
      <button aria-label="取消跨界建群" :disabled="busy" @click="close"><X/></button></header>
    <div class="sheet-body" ref="body" tabindex="-1" :inert="busy">
      <template v-if="step===1">
        <h3>要继续原来的经历吗？</h3>
        <button v-for="p in paths" :key="p.id" class="invite" :aria-pressed="path===p.id" :data-path="p.id"
          :disabled="busy" @click="load(p.id)"><Globe/><span><b>{{p.title}}</b><small>{{p.hint}}</small></span><Check v-if="path===p.id"/></button>
        <template v-if="path!=='new'">
          <label v-if="targets.length">生活分支<select data-cross-branch v-model="branch" :disabled="busy" @change="load(path)">
            <option v-for="b in targets" :key="b.id" :value="b.id">{{b.title}}</option>
          </select></label>
          <p v-else>还没有可用的跨界生活分支。先新建空间，或在世界页恢复已归档的空间。</p>
        </template>
        <label v-if="path!=='reuse'">{{path==='new'?'空间名称':'独立分支名称'}}<input data-cross-name maxlength="80" v-model="name" placeholder="取一个容易找到的名字"></label>
        <template v-if="plan && !busy">
          <template v-if="path==='copy'">
            <p>复制「{{plan.branch}}」当前的 {{plan.places.length}} 个环境、{{plan.people.length}} 位人物和我的身份、固定稿与形象、{{plan.relations}} 条关系及 {{plan.grants}} 段有效披露。副本人物交由模拟演员控制。</p>
            <small>不带原会话、草稿、人物备注、任务、服务批准和费用。不会切换后台。</small>
            <p v-if="plan.shared.length">原分支保留 · {{plan.shared.join('、')}}</p>
          </template>
          <template v-if="path==='reuse'">
            <p>我的身份 · {{home}}。{{plan.shared.join('、') || '还没有关联会话'}}。需要换身份可选独立副本。</p>
            <p v-for="s in plan.people.filter(s=>s.existing)" :key="s.id">{{s.name}} · {{place(s.environment)}}<br><small>{{s.shared.join('、') || '暂未加入会话'}}</small></p>
          </template>
          <template v-if="!plan.places.length || plan.people.length<2">
            <p>请先准备来源世界和两位人物。可以用原型，下一步再指定环境。</p>
            <button data-cross-worlds @click="close();emit('worlds')">前往世界</button><button @click="close();emit('people')">前往角色</button>
          </template>
        </template>
      </template>
      <template v-else-if="plan && me">
        <template v-if="step===2">
          <h3>我的身份{{plan.me.name==='我'?'':' · '+plan.me.name}}</h3>
          <div class="group-grid">
            <label>参与方式<select data-cross-mode v-model="mode" :disabled="path==='reuse'" @change="me.environment=null">
              <option value="remote">现实身份远程</option><option value="local">所属世界</option><option value="independent">独立参与者</option>
            </select></label>
            <label v-if="mode==='local'">所属环境<select data-cross-home v-model="me.environment" :disabled="path==='reuse'">
              <option :value="null">请选择生活环境</option><option v-for="e in plan.places" :key="e.id" :value="e.id">{{e.title}}</option>
            </select></label>
            <label>我的群内称呼<input v-model="me.pick.label" maxlength="80"></label>
          </div>
          <small>{{home}}。{{mode==='local'?'仅在所属环境具备线下接触的环境条件。':'没有本地环境，不能线下接触。'}}</small>
          <h3>选择人物 · 已选 {{members.length}} 位</h3>
          <small v-if="path==='copy'">选择副本中入群的人物。新实例保留固定稿和已披露内容，不带聊天记录或服务授权。</small>
          <small v-else>已放置的人物按实例区分。新人物只取当前稿，默认仅本地，不携带原会话与知情。两个时期请分别选择人物版本。</small>
          <template v-for="s in plan.people" :key="s.id">
            <button class="invite" :data-cross-person="s.id" :aria-pressed="!!selected(s)" @click="toggle(s)">
              <span><b>{{s.name}} · 第 {{s.edition}} 版</b>
                <small>{{s.existing?(path==='copy'?'复制此实例':'沿用此实例'):s.environment?'世界人物 → 新实例':'原型 → 新实例'}} · {{place(s.environment) || '自选来源世界'}}
                  {{plan.people.some(x=>x.name===s.name && x.id!==s.id && x.environment===s.environment && x.existing===s.existing)?' · '+s.id.slice(0,6):''}}</small>
              </span><Check v-if="selected(s)"/>
            </button>
            <section v-for="m in members.filter(m=>m.pick.source===s.id)" :key="s.id" class="cross-picked">
              <label v-if="!s.environment">来源与生活环境<select v-model="m.environment"><option :value="null">请选择</option>
                <option v-for="e in plan.places" :key="e.id" :value="e.id">{{e.title}}</option></select></label>
              <small v-if="s.existing && path==='reuse'">继续共用 · {{s.shared.join('、') || '暂无其他会话'}}</small>
              <div class="group-grid">
                <label>时期或别名<input data-period v-model="m.intro.period" maxlength="80"></label>
                <label>群内称呼<input data-cross-label v-model="m.pick.label" maxlength="80"></label>
              </div>
            </section>
          </template>
        </template>
        <template v-else-if="!review">
          <div class="group-grid">
            <label>群名<input data-cross-title v-model="label" maxlength="80"></label>
            <label>群封面<select v-model="cover"><option :value="null">默认封面</option>
              <option v-if="plan.cover" :value="plan.cover">空间封面</option>
              <option v-for="e in covers" :key="e.id" :value="e.cover">{{e.title}} · 封面</option>
            </select></label>
          </div>
          <label>群缘起 · 全员可见<textarea rows="2" data-cross-origin v-model="origin" maxlength="2000" placeholder="是什么让这些陌生人第一次联系上？"/></label>
          <label>补充约定（可选）<input v-model="rules" maxlength="1000"></label>
          <small>称呼、时期、生活环境和媒介理解会公开给本群。动机、留下理由和陌生态度仅作者可见。</small>
          <section class="pick" v-for="(m,i) in all" :key="i" data-cross-seat>
            <b>{{i?seatTitle(m):m.pick.label}} · {{i?place(m.environment):home}}</b>
            <div class="group-grid">
              <label>通讯媒介<input data-medium v-model="m.pick.medium" maxlength="80"></label>
              <label>如何理解媒介<input v-model="m.intro.understanding" maxlength="200"></label>
              <label>加入动机<input v-model="m.pick.motive" maxlength="1000"></label>
              <label>留下的理由<input v-model="m.intro.stay" maxlength="500"></label>
              <label>对陌生人的态度<input v-model="m.intro.attitude" maxlength="500"></label>
              <label v-if="i?source(m)?.avatar:plan.me.avatar" class="row"><input type="checkbox" v-model="m.pick.showArt">使用头像</label>
            </div>
          </section>
        </template>
        <template v-else>
          <h3>{{label}} · {{path==='new'?name:plan.space}} / {{path==='copy'?name:plan.branch}}</h3>
          <p>{{origin}}</p><p v-if="rules">{{rules}}</p>
          <small>{{cover?'使用选定封面':'默认封面'}} · 群内公开下列称呼、时期、媒介及环境。动机与态度仅作者可见。</small>
          <p class="cross-boundary">共用生活分支时钟，各自在固定环境生活。跨环境只能交流文字与知识，即使地名相同也不能碰面、赴约或交易。</p>
          <div class="review-pick" v-for="(m,i) in all" :key="i">
            <b>{{i?seatTitle(m):m.pick.label}} · {{m.pick.medium}}</b>
            <p>{{i?place(m.environment):home}} · {{m.intro.understanding}}</p>
            <small v-if="i">{{source(m)?.name}} · 第 {{source(m)?.edition}} 版 · {{source(m)?.existing?(path==='copy'?'建立副本实例':'沿用实例'):'新实例，仅本地'}}</small>
            <small v-if="path==='reuse'"> 继续共用 · {{(i?source(m)?.shared:plan.shared)?.join('、') || '暂无其他会话'}}</small>
          </div>
          <p v-if="path==='copy'">复制原分支的全部人物、环境、身份、关系和有效披露。仅所选人物入群。后续互不改写，不带旧聊天、任务、服务批准或费用。</p>
          <p v-else-if="path==='new'">建立独立的首个生活分支，不改写原世界和会话。</p>
          <small>只建群，不切换后台，不自动邀请回应。</small>
        </template>
      </template>
    </div>
    <p v-if="error" role="alert" class="group-error">{{error}}</p>
    <footer>
      <button @click="close" :disabled="busy">{{pending?'稍后核对':'取消'}}</button>
      <button v-if="step>1 && !pending" data-cross-back :disabled="busy" @click="go(review?3:step-1)">上一步</button>
      <button v-if="refresh" data-cross-refresh :disabled="busy" @click="load(path,true)">重新核对来源</button>
      <button v-else-if="step<3" class="primary" data-cross-next :disabled="busy || !plan || !plan.places.length || plan.people.length<2 || !(step===1?named:ready)" @click="go(step+1)">下一步<ArrowRight/></button>
      <button v-else class="primary" data-cross-confirm :disabled="busy || !valid || !connected" @click="confirm">{{busy?'正在核对…':pending?'核对建群结果':review?'确认建群':'预览影响'}}</button>
    </footer>
  </dialog>
</template>
