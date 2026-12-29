<script lang="ts">
// 仅保留本次打开窗口中的定位，不缓存手稿、人物资料或任何授权。
let lastView:{card:string;instance:string;panel:string;secret?:string;scroll:number}|undefined
</script>
<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, ref, watch } from 'vue'
import CharacterTrial from './CharacterTrial.vue'
import ArchiveDialog from './ArchiveDialog.vue'
import OpenChat from './OpenChat.vue'
import CreationStudio from './CreationStudio.vue'
import { Archive as ArchiveIcon, ArrowLeft, Files, GitBranch, LockKeyhole, Sparkles, BookUser, ChevronRight, Layers, Pencil, Plus, RotateCcw, Search, Trash2, UserRound, UsersRound } from '@lucide/vue'
import ProfileEditor from './ProfileEditor.vue'
import Knowledge from './Knowledge.vue'
import { levels, groups, visibility, draft, differences, type Level, type Archive, type Fragment, type Receiver, type Disclosure } from './profiles'
import Wardrobe from './Wardrobe.vue'
import ImageField from './ImageField.vue'
import ZoomImage from './ZoomImage.vue'
import { avatar, portrait, type Look } from './looks'
import { api, connected } from './service'
import type { World } from './context'

type Card = { id:string; worldId:string|null; prototypeId:string|null; archived:boolean }
type Revision = { level:Level; id:string; cardId:string; name:string; number:number; text:string }
type Instance = { id:string; branchId:string; cardRevisionId:string|null; environmentId:string|null
  alias:string|null; notes:string|null; participation:string|null; sourceInstanceId:string|null }
type Relation = { id:string; fromId:string; toId:string; kind:string; description:string }
type Roster = { fragments:(Fragment & {sourceFragmentId?:string})[];disclosures:Disclosure[];receivers:Receiver[]; looks:Look[]; revision:string; profile:{nickname:string;introduction:string}; cards:Card[]
  revisions:Revision[]; instances:Instance[]; relations:Relation[] }
const props=defineProps<{ worlds:World[]; identity?:boolean; context?:string;contextBranch?:string; error:string; refresh:()=>Promise<void>;prepareArchive?:()=>Promise<boolean> }>()
defineEmits<{worlds:[];chat:[id:string]}>()
const data=ref<Roster>(), loading=ref(false), failure=ref(''), feedback=ref('')
const openPrivate=ref<InstanceType<typeof OpenChat>>()
const compact=ref(false), detail=ref<Level|''>(''), panel=ref('档案')
function grouped<T>(rows:T[],key:(item:T)=>string|null|undefined){
  const all=new Map<string,T[]>()
  for(const item of rows){
    const id=key(item)
    if(!id)continue
    if(!all.has(id))all.set(id,[])
    all.get(id)!.push(item)
  }
  return all
}
const fragmentsByRevision=computed(()=>grouped(data.value?.fragments??[],f=>f.revisionId))
const fragments=(id?:string)=>fragmentsByRevision.value.get(id??'')??[]
const search=ref(''), filter=ref(''), versions=ref(false), selected=ref('')
const archive=ref<InstanceType<typeof ArchiveDialog>>(), archived=ref(false)
const modal=ref<HTMLDialogElement>(), busy=ref(false), issue=ref('')
const studio=ref<InstanceType<typeof CreationStudio>>()
const profileEditor=ref<InstanceType<typeof ProfileEditor>>(), confirmTarget=ref<HTMLElement>()
const knowledge=ref<InstanceType<typeof Knowledge>>(), invitation=ref<HTMLDialogElement>()
const secret=ref<string>(), adding=ref<{subject:string;fragment:string;branch:string}>(), memberCard=ref('')
const compareAll=ref(false), expandedName=ref(false)
const newBranch=ref<{purpose:string;sources:string[];revision:string}>()
const actions={version:'建立世界版本',place:'加入分支',apply:'对比并应用新版',branch:'添加分支',
  profile:'编辑全局资料',identity:'分支身份',instance:'编辑实例',relation:'添加初始关系',editRelation:'编辑初始关系'}
type Action=keyof typeof actions
const modes:Record<string,string>={local:'所属世界',remote:'现实身份（远程）',independent:'独立参与者'}
const form=ref<{action:Action;revision:string;operationId:string;id?:string;worldId:string;branchId:string;
  environmentId:string;name:string;text:string;mode:string;otherId:string;selected:string[];relationId?:string;
  archive?:Archive;picture?:{id:string|null;inherit:boolean};useName:boolean;useText:boolean}>()
const uploading=ref(false), focusId=ref('')
const lookSets=computed(()=>grouped(data.value?.looks??[],l=>l.version.kind==='look'?l.version.cardId??l.version.instanceId:null))
const looks=(id:string)=>lookSets.value.get(id)??[]
const picture=(id?:string)=>data.value?.looks.find(l=>l.version.kind==='avatar' && l.version.instanceId===(id??null))?.version
const photo=(id?:string)=>id && picture(id)?.inherit===false?picture(id)?.avatar:picture()?.avatar
const focused=computed(()=>placed.value.find(i=>i.id===focusId.value))
const displayed=computed(()=>focused.value?pinned(focused.value):info.value)
const members=computed(()=>instances.value.filter(i=>i.branchId===focused.value?.branchId)
  .map(i=>({id:i.id,label:label(i)+(i.id===focused.value?.id?'（本人）':''),
    archived:inactive(i),
    detail:i.cardRevisionId?(i.alias?pinned(i).name+' · ':'')+'第 '+pinned(i).number+' 版':'我的分支身份',
    photo:i.cardRevisionId?avatar(looks(i.id)[0]):photo(i.id)})))
const root=()=>modal.value?.closest('main')
function focus(id='') {
  panel.value='档案';focusId.value=id;secret.value=undefined
  expandedName.value=false;feedback.value='';root()?.scrollTo(0,0)
}
let openOnLoad=false
let pendingLink:import('./creation').DraftLink|undefined
function resume(link:import('./creation').DraftLink){
  if(!studio.value){pendingLink=link;return}
  void studio.value.resume(link.id,link.taskId)
}
function openStudio(ai:boolean,seed?:Revision){
  adding.value=undefined
  if(!studio.value){openOnLoad=true;return}
  void studio.value.open(ai,seed)
}
function createFromIdea(){openStudio(true)}
defineExpose({createFromIdea,resume})
onBeforeUnmount(()=>{
  if(!props.identity && data.value) lastView={card:selected.value,instance:focusId.value,
    panel:panel.value,secret:secret.value,scroll:root()?.scrollTop??0}
})
let sequence=0
async function read() {
  const n=++sequence
  loading.value=true
  try {
    const result:Roster=await api(props.identity?'identity':'people')
    if(n!==sequence)return
    const previous=!data.value && !props.identity?lastView:undefined
    if(!props.identity){
      const demo='00000000-0000-0000-0000-000000000000'
      result.receivers.push({id:demo,revision:demo,name:'本地模拟演员（仅本机）'})
    }
    data.value=result
    failure.value=''
    if(previous){
      selected.value=previous.card
      focusId.value=previous.instance
      panel.value=previous.panel
      secret.value=previous.secret
    }
    if(selected.value && !card.value || focusId.value && !focused.value){
      choose()
      feedback.value='上次打开的人物或分支已变化，请重新选择。'
    }
    await nextTick()
    if(n!==sequence)return
    if(previous && card.value)root()?.scrollTo(0,previous.scroll)
    if(pendingLink){const link=pendingLink;pendingLink=undefined;resume(link)}
    else if(openOnLoad){openOnLoad=false;openStudio(true)}
  } catch { if(n===sequence) failure.value='资料加载失败，请重试。' }
  finally { if(n===sequence) loading.value=false }
}
watch(()=>props.worlds,()=>{ if(!form.value && !busy.value) void read() },{immediate:true})
const active=computed(()=>props.worlds.filter(w=>!w.archived))
const world=(id?:string|null)=>props.worlds.find(w=>w.id===id)
const branches=computed(()=>props.worlds.flatMap(w=>w.branches.map(b=>({...b,world:w}))))
const branch=(id:string)=>branches.value.find(b=>b.id===id)
const currentBranch=computed(()=>branch(form.value?.branchId??''))
const cards=computed(()=>data.value?.cards??[])
const instances=computed(()=>data.value?.instances??[])
const users=computed(()=>branches.value.flatMap(b=>instances.value.filter(i=>!i.cardRevisionId && i.branchId===b.id)))
const revisions=computed(()=>{
  const latest=new Map<string,Revision>(),byId=new Map<string,Revision>()
  for(const r of data.value?.revisions??[]){
    if((latest.get(r.cardId)?.number??0)<r.number)latest.set(r.cardId,r)
    byId.set(r.id,r)
  }
  return {latest,byId}
})
const latest=(id:string)=>revisions.value.latest.get(id)!
const pinned=(i:Instance)=>revisions.value.byId.get(i.cardRevisionId!)!
const byId=(id:string)=>instances.value.find(i=>i.id===id)!
const name=(i:Instance)=>i.alias??(i.cardRevisionId?pinned(i).name:data.value!.profile.nickname)
const tag=(id:string)=>id.slice(0,6)
function label(i:Instance) {
  const same=instances.value.some(x=>x.id!==i.id && x.branchId===i.branchId && name(x)===name(i))
  return name(i)+(same?' · '+tag(i.id):'')
}
const versionGroups=computed(()=>grouped(cards.value,c=>c.prototypeId))
const versionList=(id:string)=>versionGroups.value.get(id)??[]
const reason=(c:Card)=>[c.archived?'已归档':'',c.worldId && !world(c.worldId)?'所属世界暂不可用':world(c.worldId)?.archived?'世界已归档':''].filter(Boolean).join(' · ')
const unavailable=computed(()=>new Set(cards.value.filter(reason).map(c=>c.id)))
const inactive=(i:Instance)=>!!i.cardRevisionId && unavailable.value.has(pinned(i).cardId)
const catalog=computed(()=>cards.value.filter(c=>unavailable.value.has(c.id)===archived.value &&
  (archived.value || !!c.worldId===versions.value) &&
  (!(versions.value || archived.value) || !filter.value || c.worldId===filter.value) &&
  (!detail.value || latest(c.id).level===detail.value) &&
  latest(c.id).name.toLowerCase().includes(search.value.trim().toLowerCase())))
const card=computed(()=>cards.value.find(c=>c.id===selected.value))
const locked=computed(()=>!!card.value && unavailable.value.has(card.value.id))
function manage(action:'archive'|'restore'|'delete'){
  const c=card.value
  if(!c || !connected.value || loading.value || failure.value || props.error || focused.value)return
  archive.value?.open('card',c.id,action,c.worldId?'世界人物版本':'角色原型')
}
async function applied({action,id}:{action:string;id:string}){
  const version=!!card.value?.worldId
  await props.refresh()
  await read()
  if(failure.value || props.error || selected.value && selected.value!==id)return
  if(action==='delete'){
    choose()
    feedback.value='已永久删除人物。'
  }else if(card.value){
    if(action==='restore' && !locked.value){archived.value=false;versions.value=version;filter.value=''}
    feedback.value=action==='archive'?'已归档，可从图鉴的「已归档」中找回。':locked.value?'已恢复人物，所属世界仍需恢复。':'已恢复人物。'
  }
}
const info=computed(()=>card.value && latest(card.value.id))
const target=computed(()=>world(card.value?.worldId))
const placed=computed(()=>instances.value.filter(i=>i.cardRevisionId && pinned(i).cardId===selected.value))
const outdated=computed(()=>placed.value.filter(i=>i.cardRevisionId!==info.value?.id))
const oldHere=computed(()=>focused.value?outdated.value.filter(i=>i.id===focused.value!.id):outdated.value)
const scope=computed(()=>[target.value?.settings.name??'角色原型',focused.value && branch(focused.value.branchId)?.name,
  (focused.value?'固定':'')+'第 '+displayed.value?.number+' 版'].filter(Boolean).join(' · '))
const biography=computed(()=>fragments(displayed.value?.id).filter(f=>f.text))
const entryOptions=computed(()=>cards.value.filter(c=>!unavailable.value.has(c.id) && (c.worldId===target.value?.id || !c.worldId)))
const names=computed(()=>grouped(cards.value,c=>latest(c.id).name))
const duplicate=(id:string)=>(names.value.get(latest(id).name)?.length??0)>1
const branchLabel=(i:Instance)=>branch(i.branchId)?.name+' · '+label(i)
const changesByRevision=computed(()=>{
  const changed=new Map<string,string[]>()
  for(const i of oldHere.value){
    const id=pinned(i).id
    if(!changed.has(id))changed.set(id,differences(fragments(id),fragments(info.value?.id)))
  }
  return changed
})
const changed=(i:Instance)=>changesByRevision.value.get(pinned(i).id)??[]
const compared=(i:Instance,r:Revision)=>fragments(r.id).filter(f=>f.text && (compareAll.value || changed(i).includes(groups[f.section])))
const peers=computed(()=>instances.value.filter(i=>i.branchId===form.value?.branchId && i.id!==form.value?.id && !inactive(i)))
const links=(id:string)=>data.value!.relations.filter(r=>r.fromId===id || r.toId===id)
function choose(id='') {
  focus()
  adding.value=undefined
  selected.value=id
}
function guide(id='') {
  secret.value=id
  panel.value='版本与分支'
  root()?.scrollTo(0,0)
}
function visitVersion(id:string){
  const desired=secret.value
  choose(id)
  if(desired!==undefined && !locked.value)guide(desired)
}
async function openSecret(instance:Instance,id='') {
  if(!instance || !placed.value.some(i=>i.id===instance.id) || locked.value || failure.value || !connected.value)return
  focus(instance.id)
  await nextTick()
  if(focused.value?.id!==instance.id || !knowledge.value)return
  // 只沿实际片段来源回到同一条，找不到时让作者重新选择，绝不按位置猜测。
  const match=fragments(instance.cardRevisionId!).find(f=>f.id===id || f.sourceFragmentId===id)
  knowledge.value.start(id?(match?.id??id):undefined)
}
function secrets(id=''){
  const person=focused.value??(placed.value.length===1?placed.value[0]:undefined)
  if(person)void openSecret(person,id)
  else guide(id)
}
function resolveSecret(){
  if(oldHere.value.length)void start('apply')
  else {focus();openStudio(false,info.value)}
}
function invite(fragment:string){
  memberCard.value=''
  adding.value={subject:focusId.value,branch:focused.value!.branchId,fragment}
  invitation.value?.showModal()
}
function returnToSecret(){
  invitation.value?.close()
  const back=adding.value
  adding.value=undefined
  if(back && focused.value?.id===back.subject)void openSecret(focused.value,back.fragment)
}
function addMember(create=false){
  invitation.value?.close()
  if(create)void studio.value?.open(false)
  else void start(cards.value.find(c=>c.id===memberCard.value)?.worldId?'place':'version',
    undefined,undefined,memberCard.value)
}
async function disclosed(id:string){
  await read()
  if(failure.value)return
  feedback.value='已保存当前分支的知情范围，可在知情预览中核对。'
  await nextTick()
  root()?.querySelector<HTMLElement>('[data-fragment="'+id+'"]')?.scrollIntoView({block:'nearest'})
}
async function dressed(){
  const id=focusId.value || selected.value
  await read()
  if(!failure.value && id===(focusId.value || selected.value))
    feedback.value='已保存外观 · '+(focused.value?branchLabel(focused.value):info.value?.name)
}
function setEnvironment() {
  const f=form.value!
  const env=currentBranch.value?.environments??[]
  f.environmentId=env.length===1 ? env[0].id : ''
}
async function start(action:Action,item?:Instance,link?:Relation,fromCard?:string,destination?:string) {
  const setting=['version','apply'].includes(action)?(fromCard?latest(fromCard):info.value):undefined
  const profile=action==='profile'?data.value!.profile:undefined
  const relation=action==='relation'||action==='editRelation'
  const personal=action==='identity'
  const dest=adding.value?target.value:active.value.find(w=>w.id===props.context)??active.value[0]
  const branchId=item?.branchId??destination??(action==='place'?adding.value?.branch??
    (target.value?.branches.length===1?target.value.branches[0].id:''):'')
  compareAll.value=false
  newBranch.value=action==='branch'?{purpose:target.value!.isSpace?'life':'creation',sources:[],revision:target.value!.revision}:undefined
  form.value={action,revision:data.value!.revision,operationId:crypto.randomUUID(),
    id:item?.id??fromCard??card.value?.id,worldId:action==='version'?dest?.id??'':'',branchId,
    name:profile?.nickname??setting?.name??item?.alias??(personal?data.value!.profile.nickname:''),
    text:relation?link?.description??'':profile?.introduction??setting?.text??item?.notes??(personal?data.value!.profile.introduction:''),
    mode:link?.kind??item?.participation??(relation?'fact':''),otherId:link?.toId??(action==='apply'?setting!.id:''),
    relationId:link?.id,selected:[],useName:personal && item?.alias==null,useText:personal && item?.notes==null,
    archive:action==='version'?draft(setting!.level,fragments(setting!.id),true):undefined,
    picture:personal||profile?{id:picture(item?.id)?.avatar??null,inherit:personal && picture(item?.id)?.inherit!==false}:undefined,
    environmentId:item?.environmentId??''}
  if(action==='place') setEnvironment()
  issue.value=''
  feedback.value=''
  await nextTick()
  modal.value?.showModal()
  if(modal.value)modal.value.scrollTop=0
}
function close() {
  if(busy.value || uploading.value) return
  modal.value?.close()
  form.value=undefined
  if(adding.value)returnToSecret()
}
async function created(id:string){
  await read()
  if(failure.value)return
  if(adding.value && focused.value?.id===adding.value.subject && cards.value.some(c=>c.id===id && !c.worldId)) {
    await start('version',undefined,undefined,id)
    return
  }
  search.value='';filter.value='';detail.value='';archived.value=false
  choose(id)
  feedback.value='已保存「'+info.value?.name+'」 · '+scope.value
}
watch([()=>form.value?.worldId,()=>form.value?.name],()=>{
  if(form.value?.archive)form.value.archive.confirmKnowledge=form.value.archive.confirmService=false
},{flush:'sync'})
async function save() {
  const f=form.value
  if(!f || busy.value || uploading.value) return
  issue.value=profileEditor.value?.verify()??''
  if(issue.value)return
  busy.value=true
  try {
    if(f.action==='branch' && newBranch.value && target.value){
      const id=target.value.id
      const result:{branchId:string}=await api('worlds',{operationId:f.operationId,action:'branch',worldId:id,
        name:f.name,...newBranch.value})
      modal.value?.close()
      form.value=undefined
      await props.refresh()
      await read()
      if(target.value?.id===id && branch(result.branchId) && !failure.value)await start('place',undefined,undefined,undefined,result.branchId)
      else feedback.value='分支已添加，请刷新后再确认加入。'
      return
    }
    const {useName,useText,...cmd}=f
    const result:{id:string}=await api('people',{...cmd,
      picture:f.picture?.inherit?{inherit:true,id:null}:f.picture,name:useName?null:f.name,text:useText || f.archive?null:f.text,
      worldId:f.worldId||null,branchId:f.branchId||null,otherId:f.otherId||null,
      environmentId:f.action==='place'||(f.action==='identity' && f.mode==='local')?f.environmentId||null:null})
    modal.value?.close()
    form.value=undefined
    await read()
    if(failure.value)return
    if(adding.value && focused.value?.id===adding.value.subject) {
      if(f.action==='version')await start('place',undefined,undefined,result.id)
      else if(f.action==='place')returnToSecret()
      return
    }
    if(f.action==='version') {
      search.value=''; filter.value='';detail.value=''; visitVersion(result.id)
      panel.value='版本与分支'
    } else if(f.action==='place'){
      if(secret.value!==undefined){await openSecret(byId(result.id),secret.value);return}
      panel.value='版本与分支'
    } else if(f.action==='apply' || f.action==='relation' || f.action==='editRelation'){
      panel.value=f.action==='apply'?'版本与分支':'关系'
    }
    feedback.value=f.action==='apply'?'已更新选中的 '+f.selected.length+' 个分支身份。':'已保存 · '+actions[f.action]+
      (f.branchId?' · '+branch(f.branchId)?.name:f.action==='version'?' · '+scope.value:'')
  } catch(e) {
    issue.value=e instanceof TypeError || e instanceof SyntaxError ? '保存结果未知，保留内容并重试可核对原操作。' :
      e instanceof Error ? e.message : '保存失败，请重试。'
  } finally { busy.value=false }
}
</script>
<template>
  <div class="people">
    <div v-if="error || failure" role="alert" class="line">{{ error || failure }}<button @click="error?refresh():read()">重试</button></div>
    <div v-else-if="!connected" role="alert">正在重新连接本机服务…</div>
    <h2 v-if="!data">{{ failure ? '资料暂不可用' : '正在加载资料…' }}</h2>
    <template v-else>
      <div class="line spread tools">
        <h2 v-if="identity"><UserRound/>个人资料</h2>
        <div v-else-if="card" class="line">
          <button data-return @click="choose()"><ArrowLeft/>角色图鉴</button><ChevronRight/>
          <button v-if="card.prototypeId" data-parent @click="choose(card.prototypeId)">原型 · {{ latest(card.prototypeId).name }}</button>
          <ChevronRight v-if="card.prototypeId"/>
          <span>{{ card.worldId?target?.settings.name+' · 世界版本':'角色原型' }}</span>
        </div>
        <div v-else class="line">
          <button :aria-pressed="!versions && !archived" @click="versions=archived=false;filter=''"><BookUser/>按原型</button>
          <button :aria-pressed="versions && !archived" data-versions @click="versions=true;archived=false;filter=''"><Layers/>全部版本</button>
          <button data-archived-card :aria-pressed="archived" @click="archived=true;filter=''"><ArchiveIcon/>已归档</button>
          <select v-if="versions || archived" v-model="filter" aria-label="筛选世界">
            <option value="">全部世界</option>
              <option v-for="w in archived?worlds:active" :value="w.id" :key="w.id">{{ w.settings.name }} · {{ tag(w.id) }}{{ w.archived?'（归档）':'' }}</option>
          </select>
          <select v-model="detail" aria-label="筛选详细程度"><option value="">全部档位</option>
            <option v-for="(title,key) in levels" :value="key" :key="key">{{title}}</option></select>
          <button @click="compact=!compact">{{compact?'立绘卡片':'紧凑列表'}}</button>
          <label class="search"><Search/><input type="search" v-model="search" placeholder="搜索角色与草稿" aria-label="搜索角色与草稿"/></label>
        </div>
        <div class="line">
          <span role="status">{{ loading?'正在加载…':feedback }}</span>
          <button :disabled="loading || busy" @click="refresh">刷新</button>
          <template v-if="card && !focused">
            <button v-if="!card.archived" data-archive-card :disabled="loading || !connected || !!failure || !!error" @click="manage('archive')"><ArchiveIcon/>归档{{card.worldId?'世界版本':'原型'}}</button>
            <button v-else data-restore-card :disabled="loading || !connected || !!failure || !!error" @click="manage('restore')"><RotateCcw/>恢复{{card.worldId?'世界版本':'原型'}}</button>
            <button data-delete-card :disabled="loading || !connected || !!failure || !!error" @click="manage('delete')"><Trash2/>永久删除</button>
          </template>
          <template v-if="!identity && !card && cards.length">
            <button :disabled="loading || busy" data-create-person @click="studio?.open(false)"><Plus/>手动创建</button>
            <button :disabled="loading || busy" class="primary" data-ai-person @click="studio?.open()"><Sparkles/>从灵感创建</button>
          </template>
        </div>
      </div>
      <ArchiveDialog v-if="!identity && prepareArchive" ref="archive" :current="card?.id" :prepare="prepareArchive" @applied="applied" @refresh="refresh"/>
      <CreationStudio v-if="!identity" ref="studio" kind="person" :worlds="worlds" :receivers="data.receivers"
        :fragments="data.fragments" :cards="data.cards" :revisions="data.revisions" :search="search"
        :hide-drafts="!!card || archived" @saved="created" @dismissed="adding && returnToSecret()"/>
      <template v-if="identity">
        <div class="portrait line">
          <ZoomImage v-if="photo()" :id="photo()!" title="全局头像" class="round"/>
          <div v-else class="monogram">{{ Array.from(data.profile.nickname)[0] }}</div>
          <div class="grow"><small>全局身份</small><h2 data-profile-name>{{ data.profile.nickname }}</h2>
            <p>{{ data.profile.introduction || '还没有填写简介' }}</p></div>
          <button data-profile @click="start('profile')"><Pencil/>编辑资料</button>
        </div>
        <h2>生活分支 · {{ users.length }}</h2>
        <p>未单独设置的头像、昵称和简介会跟随全局资料。每条分支独立保留自己的关系和经历。</p>
        <p v-if="!users.length">创建生活分支后，可以在这里设置身份。</p>
        <div class="grid">
          <article v-for="u in users" :key="u.id" data-user>
            <small>{{ branch(u.branchId)?.world.settings.name }} · {{ branch(u.branchId)?.name }} · {{ tag(u.id) }}</small>
            <div class="line spread"><ZoomImage v-if="photo(u.id)" :id="photo(u.id)!" title="分支头像" class="round"/><h3>{{ name(u) }}</h3>
              <button v-if="!branch(u.branchId)?.world.archived" data-identity @click="start('identity',u)">设置身份</button>
              <span v-else>已归档</span></div>
            <p>{{ (u.notes??data.profile.introduction) || '暂无简介' }}</p>
            <small>{{ picture(u.id)?.inherit===false?'独立头像':'继承头像' }} · {{ u.alias===null?'继承昵称':'独立昵称' }} · {{ u.notes===null?'继承简介':'独立简介' }}</small>
            <div v-if="branch(u.branchId)?.world.isSpace">{{ modes[u.participation!] }}
              {{ branch(u.branchId)?.environments.find(e=>e.id===u.environmentId)?.source.name }}</div>
          </article>
        </div>
      </template>
      <template v-else-if="card && info">
        <div class="dossier">
          <div class="person-head" v-if="displayed">
            <div v-if="focused" class="line">
              <button @click="focus()">返回世界版本</button>
              <select :value="focused.id" aria-label="切换分支实例" data-instance-choice @change="focus(($event.target as HTMLSelectElement).value)">
                <option v-for="i in placed" :key="i.id" :value="i.id">{{branchLabel(i)}}</option>
              </select>
            </div>
            <small class="line eyebrow"><BookUser/>{{scope}} · {{levels[displayed.level]}} {{locked?'· '+reason(card)+' · 仅供查看':''}}</small>
            <div class="line">
              <ZoomImage v-if="avatar(looks(focused?.id??card.id)[0])" :id="avatar(looks(focused?.id??card.id)[0])!" title="人物头像" class="round"/>
              <div class="grow">
                <h2 data-card-title :class="{expanded:expandedName}">{{focused?name(focused):info.name}}</h2>
                <button v-if="(focused?name(focused):info.name).length>10" class="minor" :aria-expanded="expandedName"
                  @click="expandedName=!expandedName">{{expandedName?'收起':'显示全名'}}</button>
              </div>
              <div v-if="!locked && !focused" class="line">
                <button class="outline" data-ai-edit @click="openStudio(true,info)"><Sparkles/>AI 补全</button>
                <button class="primary" data-edit-card @click="openStudio(false,info)"><Pencil/>编辑设定</button>
              </div>
              <button v-else-if="focused && !locked" class="outline" @click="start('instance',focused)"><Pencil/>编辑别名与备注</button>
              <CharacterTrial v-if="!locked && !failure && !error" :loading="loading"
                :key="info.id" :card="card.id" :revision="info.id" :number="info.number" @formal="openPrivate?.begin()"/>
              <OpenChat ref="openPrivate" v-if="connected && !failure && !error && !loading" :readonly="locked || target?.isSpace"
                :key="card.id+focusId" :card="card" :data="data" :worlds="worlds" :instance="focused"
                :context="context" :branch="contextBranch" @open="$emit('chat',$event)"/>
              <Knowledge v-if="focused && target && connected && !failure && !error && !loading"
                ref="knowledge" :key="[context,contextBranch,focused.id,data.revision].join('/')" :revision="data.revision"
                :has-update="!!oldHere.length" @resolve="resolveSecret"
                :scope="scope" :world="target.id" :branch="focused.branchId" :subject="focused.id" :members="members" :readonly="locked"
                :receivers="data.receivers" :fragments="fragments(focused.cardRevisionId!)"
                :grants="data.disclosures.filter(g=>g.subjectId===focused!.id)" @saved="disclosed" @add-member="invite"/>
            </div>
            <small v-if="focused">分支身份 · 世界版姓名「{{displayed.name}}」 · 作者管理</small>
            <small v-else-if="duplicate(card.id)">同名角色 · {{tag(card.id)}}</small>
          </div>
          <Wardrobe :key="focused?.id??card.id" :id="focused?.id??card.id" :name="focused?name(focused):info.name"
            :branch="focused?.branchId" :items="looks(focused?.id??card.id)" :revision="data.revision" :scope="scope"
            :parent="looks(focused?card.id:card.prototypeId??'')[0]" :readonly="locked" @saved="dressed"/>
          <section class="sheet">
          <div class="line sheet-tabs">
            <button :aria-pressed="panel==='档案'" @click="panel='档案';secret=undefined">人物档案</button>
            <button v-if="!locked" data-secrets :data-disclose="focused?'':undefined" :aria-pressed="secret!==undefined"
              :disabled="loading || !!failure || !!error || !connected" @click="secrets()">秘密与知情</button>
            <button v-for="tab in ['关系','版本与分支']" :key="tab" :data-versions-panel="tab==='版本与分支'?'':undefined" :aria-pressed="panel===tab && secret===undefined"
              @click="panel=tab;secret=undefined">{{tab}}</button>
          </div>
          <div class="line notice" v-if="oldHere.length">
            <GitBranch/><span class="grow">{{branchLabel(oldHere[0])}} 仍使用第 {{pinned(oldHere[0]).number}} 版{{oldHere.length>1?'，共 '+oldHere.length+' 个身份待核对':''}}</span>
            <button v-if="!locked" data-apply @click="start('apply')"><Files/>对比差异</button>
          </div>
          <template v-if="panel==='档案'">
            <div class="bio" v-for="f in biography" :key="f.id" :data-fragment="f.id">
              <div class="line">
                <b>{{groups[f.section]}}</b>
                <small><LockKeyhole/>{{visibility[f.visibility]}} · {{f.providerId?(data.receivers.find(r=>r.id===f.providerId && r.revision===f.providerRevision)?.name??'服务授权失效'):'仅本地'}}</small>
                <button v-if="!locked && ['private','author'].includes(f.visibility)" :disabled="loading || !connected || !!failure || !!error"
                  class="minor" data-secret-entry @click="secrets(f.id)"><UsersRound/>让谁知道</button>
              </div>
              <p>{{f.text}}</p>
            </div>
            <p v-if="!biography.length">尚未填写档案，可从一句灵感开始。</p>
            <div class="line dossier-foot">
              <button @click="panel='版本与分支'">{{target?'分支身份 · '+placed.length:'放入世界 · '+versionList(card.id).length+' 个版本'}}</button>
              <small>状态、记忆、日程尚未开放</small>
            </div>
          </template>
          <template v-else>
          <div v-if="secret!==undefined" class="guide-note">
            <h3>让谁知道这条设定？</h3>
            <p>{{!target?'先选已有世界版本，或把原型复制到一个世界。':!target.branches.length?'这个世界还没有分支，请先添加一条。':
              !placed.length?'请先让这位人物加入一个分支。':'选择要管理的分支身份，再核对这条设定。'}} 知情人须在同一分支，加入后仍需手动告知。</p>
            <button @click="panel='档案';secret=undefined">返回档案</button>
          </div>
          <div v-if="panel==='关系'" class="line">
            <p>初始关系按分支保存。关系不会自动告知秘密。</p>
            <button v-if="!locked" @click="secrets()">设置知情人</button>
          </div>
          <div v-if="!locked && !focused" class="line version-actions">
            <button v-if="active.length" data-version :class="{primary:!target}" @click="start('version')">
              {{target?'复制为新版本':'建立世界版本'}}</button>
            <button v-if="target" data-branch :class="{primary:!target.branches.length}" @click="start('branch')"><GitBranch/>添加分支</button>
            <button v-if="target?.branches.length" data-place class="primary" @click="start('place')"><Plus/>加入分支</button>
          </div>
          <template v-if="!card.worldId">
            <h2>世界版本 · {{ versionList(card.id).length }}</h2>
            <p>每个版本独立保存。修改原型不会改动已有版本。</p>
            <button v-if="!active.length" class="primary" @click="$emit('worlds')">前往世界页创建世界</button>
            <div class="grid">
              <button class="tile" v-for="v in versionList(card.id)" :key="v.id" @click="visitVersion(v.id)">
                <small>{{world(v.worldId)?.settings.name}} · {{tag(v.id)}} {{reason(v)}}</small>
                <h3>{{latest(v.id).name}}</h3><p>{{latest(v.id).text}}</p>
              </button>
            </div>
          </template>
          <template v-else>
          <h2>{{focused?'当前分支身份':'分支身份 · '+placed.length}}</h2>
          <p v-if="!target?.branches.length">分支用于保留人物独立的关系、知情与经历。</p>
          <p v-else-if="!focused">同一分支可加入多个身份，名称、经历和关系各自独立。设定更新需手动应用。</p>
          <div class="grid">
            <article v-for="i in (focused?[focused]:placed)" :key="i.id" data-instance>
              <small>{{ branch(i.branchId)?.name }} · {{ branch(i.branchId)?.environments.find(e=>e.id===i.environmentId)?.source.name??'创作' }}
                · {{ tag(i.id) }}</small>
              <div class="line spread"><h3>{{ name(i) }}</h3><span class="badge" :class="{old:pinned(i).id!==info.id}">第 {{ pinned(i).number }} 版</span></div>
              <div class="line">
                <button v-if="!focused" @click="focus(i.id)" data-focus>查看档案与换装</button>
                <button v-if="!locked" :disabled="loading || !connected || !!failure || !!error" data-instance-secrets
                  @click="openSecret(i,secret)"><UsersRound/>秘密与知情</button>
              </div>
              <p>{{ i.notes||'暂无分支备注' }}</p>
              <div v-for="r in links(i.id)" :key="r.id" class="relation">
                <small>{{ r.kind==='fact'?'关系事实':'单向态度' }} · {{ label(byId(r.fromId)) }} → {{ label(byId(r.toId)) }}</small>
                <p>{{ r.description }}</p>
                <button v-if="!locked && !inactive(byId(r.fromId)) && !inactive(byId(r.toId))" @click="start('editRelation',byId(r.fromId),r)">修改关系</button>
              </div>
              <div v-if="!locked" class="line">
                <button data-edit-instance @click="start('instance',i)">编辑实例</button>
                <button data-relation @click="start('relation',i)">添加关系</button>
              </div>
            </article>
          </div>
          </template>
          </template>
          </section>
        </div>
      </template>
      <template v-else>
        <div class="people-empty" v-if="!catalog.length">
          <img src="./horizon.svg" alt="">
          <h2>{{ archived?'暂无匹配的归档人物':cards.length?'正式角色 · 0':'还没有正式角色' }}</h2>
          <p>{{ archived?'这里收录归档原型、世界版本和因世界归档暂停的人物。':cards.length?'暂无匹配的正式角色。可切换视图或调整筛选条件。':'从一句灵感、一张立绘或一个名字开始。之后可为不同世界写下各自的故事。' }}</p>
          <div class="line" v-if="!cards.length">
            <button data-create-person class="outline" @click="openStudio(false)"><Plus/>手动创建</button>
            <button data-ai-person class="primary" @click="openStudio(true)"><Sparkles/>从灵感创建</button>
          </div>
        </div>
        <template v-else>
          <h2>{{ archived?'已归档与暂停':versions?'世界版本':'角色原型' }} · {{ catalog.length }}</h2>
          <div class="gallery" :class="{compact}">
            <button class="tile" data-card v-for="c in catalog" :key="c.id" :title="latest(c.id).name" @click="choose(c.id)">
              <img class="mini" v-if="portrait(looks(c.id)[0])" :src="'/api/images/'+(compact?avatar:portrait)(looks(c.id)[0])+'?small=true'" loading="lazy" alt="角色立绘"/>
              <div v-else class="mini letter">{{ Array.from(latest(c.id).name)[0] }}</div>
              <div class="caption">
              <h3>{{ latest(c.id).name }}</h3>
              <small>{{levels[latest(c.id).level]}} · </small>
              <small>{{ c.worldId?world(c.worldId)?.settings.name:'原型 · '+versionList(c.id).length+' 个世界版本' }} {{duplicate(c.id)?' · '+tag(c.id):''}} {{reason(c)}}</small>
              </div>
            </button>
          </div>
        </template>
      </template>
    </template>
    <dialog ref="invitation" @cancel.prevent="returnToSecret" aria-label="加入其他人物">
      <template v-if="adding && focused">
        <h2>加入其他人物</h2>
        <p>{{scope}} · 加入后将返回{{label(focused)}}的设定。仍需手动选择知情人。</p>
        <label class="invite">选择已有世界人物，或从原型建立独立版本
          <select data-member-card v-model="memberCard">
            <option disabled value="">请选择人物</option>
            <option v-for="c in entryOptions" :key="c.id" :value="c.id">
              {{latest(c.id).name}} · {{c.worldId?'世界版本':'原型'}} · {{tag(c.id)}}
              {{instances.some(i=>i.branchId===adding?.branch && i.cardRevisionId && pinned(i).cardId===c.id)?' · 已加入，再加将建立独立身份':''}}
            </option>
          </select>
        </label>
        <div class="line spread">
          <button @click="returnToSecret">返回</button>
          <button @click="addMember(true)">新建角色</button>
          <button :disabled="!memberCard" class="primary" data-next-member @click="addMember()">下一步</button>
        </div>
      </template>
    </dialog>
    <dialog ref="modal" :class="{wide:form?.archive || form?.action==='apply'}" aria-labelledby="person-title" @cancel.prevent="close">
      <form v-if="form && data" @submit.prevent="save">
        <fieldset :disabled="busy">
          <h2 id="person-title">{{ actions[form.action] }}</h2>
          <p v-if="['place','version'].includes(form.action)">「{{latest(form.id!).name}}」 · 第 {{latest(form.id!).number}} 版
            {{form.action==='place'?' · '+target?.settings.name:''}}</p>
          <p v-if="form.branchId">{{ currentBranch?.world.settings.name }} · {{ currentBranch?.name }}</p>
          <label v-if="form.action==='version'">目标世界
            <select required data-target v-model="form.worldId" :disabled="!!adding">
              <option v-for="w in active" :key="w.id" :value="w.id">{{ w.settings.name }} · {{ tag(w.id) }}</option>
            </select>
          </label>
          <label v-if="form.action==='place'">目标分支
            <select data-destination required v-model="form.branchId" @change="setEnvironment" :disabled="!!adding">
              <option disabled value="">请选择分支</option>
              <option v-for="b in target?.branches" :key="b.id" :value="b.id">{{ b.name }} · {{ b.purpose==='creation'?'创作':'生活' }}</option>
            </select>
          </label>
          <label v-if="form.action==='identity' && currentBranch?.world.isSpace">参与方式
            <select v-model="form.mode" @change="setEnvironment" data-participation>
              <option v-for="(title,key) in modes" :value="key" :key="key">{{ title }}</option>
            </select>
          </label>
          <label v-if="(form.action==='place' && currentBranch?.purpose==='life') || (form.action==='identity' && form.mode==='local')">生活环境
            <select required v-model="form.environmentId" data-environment>
              <option disabled value="">请选择生活环境</option>
              <option v-for="e in currentBranch?.environments" :key="e.id" :value="e.id">{{ e.source.name }} · {{ tag(e.id) }}</option>
            </select>
          </label>
          <template v-if="form.action==='branch' && newBranch && target">
            <p>为「{{target.settings.name}}」添加分支。同用途的第一条分支会设为默认。不会自动切换后台或加入人物。</p>
            <label>分支名称<input type="text" data-branch-name v-model="form.name" required maxlength="80"/></label>
            <label v-if="!target.isSpace">用途
              <select v-model="newBranch.purpose"><option value="creation">创作 · 默认冻结</option><option value="life">生活</option></select>
            </label>
            <template v-else>
              <p>跨界空间只支持生活分支，请选择至少一个来源世界作为独立生活环境。</p>
              <label class="line" v-for="w in active.filter(w=>!w.isSpace)" :key="w.id">
                <input type="checkbox" v-model="newBranch.sources" :value="w.settings.id"/>
                {{w.settings.name}} · 第 {{w.settings.number}} 版 · {{tag(w.id)}}
              </label>
            </template>
          </template>
          <template v-else-if="form.action==='apply' && info">
            <div class="compare"><small>{{target?.settings.name}} · 新版 · 第 {{ info.number }} 版</small><h3>{{ info.name }}</h3></div>
            <p>保留别名、备注、关系和外观。指定知情只随原稿保留，新稿需重新披露。未选实例保留原稿。</p>
            <div class="line">
              <button type="button" :aria-pressed="!compareAll" @click="compareAll=false">仅看变化</button>
              <button type="button" data-compare-all :aria-pressed="compareAll" @click="compareAll=true">完整对照</button>
              <small>已选 {{form.selected.length}} 个身份</small>
            </div>
            <div v-for="i in oldHere" :key="i.id" class="compare" >
              <label class="line"><input data-select type="checkbox" v-model="form.selected" :value="i.id"/>
                {{ branch(i.branchId)?.name }} · {{ name(i) }} · {{ tag(i.id) }}</label>
              <small>原稿 · 第 {{ pinned(i).number }} 版 · {{ pinned(i).name }}</small>
              <span>{{levels[pinned(i).level]}} → {{levels[info.level]}} · {{changed(i).join('、')||'各组内容和权限相同'}}</span>
              <small v-if="data.disclosures.some(d=>d.subjectId===i.id)">此实例已有指定披露。更新后请重新核对知情人。</small>
              <div class="pair">
                <div v-for="r in [pinned(i),info]" :key="r.id"><b>{{r===info?'新版':'原稿'}} · {{r.name}}</b>
                  <div v-for="f in compared(i,r)" :key="f.id">
                    <small>{{groups[f.section]}} · {{visibility[f.visibility]}} · {{f.providerId?(data.receivers.find(v=>v.id===f.providerId && v.revision===f.providerRevision)?.name??'授权失效'):'仅本地'}}</small>
                    <p>{{f.text}}</p>
                  </div>
                </div>
              </div>
            </div>
          </template>
          <template v-else-if="form.action==='relation'||form.action==='editRelation'">
            <p v-if="!peers.length">请先在这个分支加入另一位人物。</p>
            <template v-else>
              <label>{{ label(byId(form.id!)) }} → 关系对象
                <select data-peer required v-model="form.otherId" :disabled="!!form.relationId">
                  <option disabled value="">请选择同一分支的对象</option>
                  <option v-for="i in peers" :key="i.id" :value="i.id">{{ name(i) }} · {{ i.cardRevisionId?'人物':'本人' }} · {{ tag(i.id) }}</option>
                </select>
              </label>
              <label>关系类型<select v-model="form.mode" :disabled="!!form.relationId">
                <option value="fact">关系事实</option><option value="attitude">单向态度</option>
              </select></label>
              <label>关系描述<textarea data-text required maxlength="6000" v-model="form.text" /></label>
            </template>
          </template>
          <template v-else>
            <p v-if="form.action==='version'">从当前设定复制，可独立改名和修改简介。不会带入分支经历。</p>
            <template v-if="form.action==='identity'">
              <button type="button" data-reset :disabled="uploading" @click="form.useName=form.useText=form.picture!.inherit=true">全部恢复继承</button>
              <label class="line"><input type="checkbox" data-use-name v-model="form.useName"/>继承昵称 · {{ data.profile.nickname }}</label>
            </template>
            <template v-if="form.picture">
              <label v-if="form.action==='identity'" class="line"><input type="checkbox" :disabled="uploading" data-inherit-avatar v-model="form.picture.inherit"/>继承全局头像</label>
              <ImageField v-if="!form.picture.inherit" label="头像" v-model="form.picture.id" @busy="uploading=$event"/>
            </template>
            <label v-if="!form.useName">{{ identity?'昵称':['place','instance'].includes(form.action)?'分支别名（留空沿用设定）':'角色名称' }}
              <input type="text" data-name v-model="form.name" :required="!['place','instance'].includes(form.action)"
                :aria-invalid="form.name.length>80" pattern=".{0,80}"/>
              <small>{{form.name.length}} / 80 {{form.name.length>80?' · 超出 '+(form.name.length-80)+'，请缩短后保存':''}}</small>
            </label>
            <label v-if="form.action==='identity'" class="line"><input type="checkbox" data-use-text v-model="form.useText"/>继承全局简介</label>
            <ProfileEditor v-if="form.archive" ref="profileEditor" :archive="form.archive" :copy="form.action==='version'"
              :source="fragments(latest(form.id!).id)" :receivers="data.receivers" :confirm-target="confirmTarget"
              @corrected="issue=''"/>
            <label v-else-if="!form.useText">{{ ['place','instance'].includes(form.action)?'分支备注':'简介' }}
              <textarea data-text maxlength="6000" rows="4" v-model="form.text" placeholder="选填，仅保存在本机" />
            </label>
          </template>
          <div class="line end">
            <div ref="confirmTarget" class="confirm-target"></div>
            <p v-if="issue" role="alert" class="grow">{{ issue }}</p>
            <button type="button" @click="close">取消</button>
            <button class="primary" data-save-person :disabled="uploading || !connected || (form.action==='apply' && !form.selected.length) ||
              (form.action==='branch' && target?.isSpace && !newBranch?.sources.length) ||
              (!form.useName && form.name.length>80) || (form.action==='relation' && !peers.length)">
              {{ busy?'保存中…':form.action==='apply'?'确认应用':form.action==='branch'?'添加分支':form.action==='place'?'确认加入':form.action==='version'?'保存独立版本':'保存' }}
            </button>
          </div>
        </fieldset>
      </form>
    </dialog>
  </div>
</template>
<style scoped src="./people.css"></style>
