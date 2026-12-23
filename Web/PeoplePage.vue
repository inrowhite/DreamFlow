<script setup lang="ts">
import { computed, nextTick, ref, watch } from 'vue'
import { BookUser, ChevronRight, Layers, Pencil, Plus, Search, UserRound } from '@lucide/vue'
import ProfileEditor from './ProfileEditor.vue'
import Knowledge from './Knowledge.vue'
import { levels, groups, visibility, draft, differences, type Level, type Archive, type Fragment, type Receiver, type Disclosure } from './profiles'
import Wardrobe from './Wardrobe.vue'
import ImageField from './ImageField.vue'
import ZoomImage from './ZoomImage.vue'
import { avatar, portrait, type Look } from './looks'
import { api, connected } from './service'
import type { World } from './context'

type Card = { id:string; worldId:string|null; prototypeId:string|null }
type Revision = { level:Level; id:string; cardId:string; name:string; number:number; text:string }
type Instance = { id:string; branchId:string; cardRevisionId:string|null; environmentId:string|null
  alias:string|null; notes:string|null; participation:string|null; sourceInstanceId:string|null }
type Relation = { id:string; fromId:string; toId:string; kind:string; description:string }
type Roster = { fragments:Fragment[];disclosures:Disclosure[];receivers:Receiver[]; looks:Look[]; revision:string; profile:{nickname:string;introduction:string}; cards:Card[]
  revisions:Revision[]; instances:Instance[]; relations:Relation[] }
const props=defineProps<{ worlds:World[]; identity?:boolean; context?:string;contextBranch?:string; error:string; refresh:()=>Promise<void> }>()
defineEmits<{worlds:[]}>()
const data=ref<Roster>(), loading=ref(false), failure=ref(''), feedback=ref('')
const compact=ref(false), detail=ref<Level|''>(''), panel=ref('档案')
const fragments=(id?:string)=>data.value?.fragments.filter(f=>f.revisionId===id)??[]
const search=ref(''), filter=ref(''), versions=ref(false), selected=ref('')
const modal=ref<HTMLDialogElement>(), busy=ref(false), issue=ref('')
const actions={prototype:'创建角色 · 原型',version:'建立世界版本',edit:'编辑设定',place:'加入分支',apply:'应用新版',
  profile:'编辑全局资料',identity:'分支身份',instance:'编辑实例',relation:'添加初始关系',editRelation:'编辑初始关系'}
type Action=keyof typeof actions
const modes:Record<string,string>={local:'所属世界',remote:'现实身份（远程）',independent:'独立参与者'}
const form=ref<{action:Action;revision:string;operationId:string;id?:string;worldId:string;branchId:string;
  environmentId:string;name:string;text:string;mode:string;otherId:string;selected:string[];relationId?:string;
  archive?:Archive;portrait?:string|null;picture?:{id:string|null;inherit:boolean};useName:boolean;useText:boolean}>()
const uploading=ref(false), focusId=ref('')
const looks=(id:string)=>data.value?.looks.filter(l=>l.version.kind==='look' && (l.version.cardId===id || l.version.instanceId===id))??[]
const picture=(id?:string)=>data.value?.looks.find(l=>l.version.kind==='avatar' && l.version.instanceId===(id??null))?.version
const photo=(id?:string)=>id && picture(id)?.inherit===false?picture(id)?.avatar:picture()?.avatar
const focused=computed(()=>placed.value.find(i=>i.id===focusId.value))
const displayed=computed(()=>focused.value?pinned(focused.value):info.value)
const members=computed(()=>instances.value.filter(i=>i.branchId===focused.value?.branchId)
  .map(i=>({id:i.id,label:name(i)+' · '+tag(i.id)+(i.id===focused.value?.id?'（本人）':'')})))
function focus(id='') {panel.value='档案';focusId.value=id; modal.value?.closest('main')?.scrollTo(0,0)}
let sequence=0
async function read() {
  const n=++sequence
  loading.value=true
  try {
    const result:Roster=await api(props.identity?'identity':'people')
    if(n===sequence) { data.value=result; failure.value='' }
  } catch { if(n===sequence) failure.value='资料加载失败，请重试。' }
  finally { if(n===sequence) loading.value=false }
}
watch(()=>props.worlds,()=>{ if(!form.value) void read() },{immediate:true})
const active=computed(()=>props.worlds.filter(w=>!w.archived))
const world=(id?:string|null)=>props.worlds.find(w=>w.id===id)
const branches=computed(()=>props.worlds.flatMap(w=>w.branches.map(b=>({...b,world:w}))))
const branch=(id:string)=>branches.value.find(b=>b.id===id)
const currentBranch=computed(()=>branch(form.value?.branchId??''))
const cards=computed(()=>data.value?.cards??[])
const instances=computed(()=>data.value?.instances??[])
const users=computed(()=>branches.value.flatMap(b=>instances.value.filter(i=>!i.cardRevisionId && i.branchId===b.id)))
const latest=(id:string)=>data.value!.revisions.find(r=>r.cardId===id)!
const pinned=(i:Instance)=>data.value!.revisions.find(r=>r.id===i.cardRevisionId)!
const byId=(id:string)=>instances.value.find(i=>i.id===id)!
const name=(i:Instance)=>i.alias??(i.cardRevisionId?pinned(i).name:data.value!.profile.nickname)
const tag=(id:string)=>id.slice(0,6)
function label(i:Instance) {
  const same=instances.value.some(x=>x.id!==i.id && x.branchId===i.branchId && name(x)===name(i))
  return name(i)+(same?' · '+tag(i.id):'')
}
const versionList=(id:string)=>cards.value.filter(c=>c.prototypeId===id)
const catalog=computed(()=>cards.value.filter(c=>!!c.worldId===versions.value &&
  (!versions.value || !filter.value || c.worldId===filter.value) &&
  (!detail.value || latest(c.id).level===detail.value) &&
  latest(c.id).name.toLowerCase().includes(search.value.trim().toLowerCase())))
const card=computed(()=>cards.value.find(c=>c.id===selected.value))
const info=computed(()=>card.value && latest(card.value.id))
const target=computed(()=>world(card.value?.worldId))
const placed=computed(()=>instances.value.filter(i=>i.cardRevisionId && pinned(i).cardId===selected.value))
const outdated=computed(()=>placed.value.filter(i=>i.cardRevisionId!==info.value?.id))
const peers=computed(()=>instances.value.filter(i=>i.branchId===form.value?.branchId && i.id!==form.value?.id))
const links=(id:string)=>data.value!.relations.filter(r=>r.fromId===id || r.toId===id)
function choose(id='') {
  focus()
  selected.value=id
  modal.value?.closest('main')?.scrollTo(0,0)
  feedback.value=''
}
function setEnvironment() {
  const f=form.value!
  const env=currentBranch.value?.environments??[]
  f.environmentId=env.length===1 ? env[0].id : ''
}
async function start(action:Action,item?:Instance,link?:Relation) {
  const setting=['version','edit','apply'].includes(action)?info.value:undefined
  const profile=action==='profile'?data.value!.profile:undefined
  const relation=action==='relation'||action==='editRelation'
  const personal=action==='identity'
  const dest=active.value.find(w=>w.id===props.context)??active.value[0]
  const branchId=item?.branchId??(action==='place' && target.value?.branches.length===1 ? target.value.branches[0].id : '')
  form.value={action,revision:data.value!.revision,operationId:crypto.randomUUID(),
    id:item?.id??card.value?.id,worldId:action==='version'?dest?.id??'':'',branchId,
    name:profile?.nickname??setting?.name??item?.alias??(personal?data.value!.profile.nickname:''),
    text:relation?link?.description??'':profile?.introduction??setting?.text??item?.notes??(personal?data.value!.profile.introduction:''),
    mode:link?.kind??item?.participation??(relation?'fact':''),otherId:link?.toId??(action==='apply'?setting!.id:''),
    relationId:link?.id,selected:[],useName:personal && item?.alias==null,useText:personal && item?.notes==null,
    archive:['prototype','edit','version'].includes(action)?draft(setting?.level??'normal',setting?fragments(setting.id):[],action==='version'):undefined,
    portrait:null,
    picture:personal||profile?{id:picture(item?.id)?.avatar??null,inherit:personal && picture(item?.id)?.inherit!==false}:undefined,
    environmentId:item?.environmentId??''}
  if(action==='place') setEnvironment()
  issue.value=''
  feedback.value=''
  await nextTick()
  modal.value?.showModal()
}
function close() {
  if(busy.value || uploading.value) return
  modal.value?.close()
  form.value=undefined
}
async function save() {
  const f=form.value
  if(!f || busy.value || uploading.value) return
  busy.value=true
  issue.value=''
  try {
    const {useName,useText,portrait:art,...cmd}=f
    const result:{id:string}=await api('people',{...cmd,
      outfit:art?{name:'初始外观',description:'',portrait:art,avatar:null,album:[]}:undefined,
      picture:f.picture?.inherit?{inherit:true,id:null}:f.picture,name:useName?null:f.name,text:useText || f.archive?null:f.text,
      worldId:f.worldId||null,branchId:f.branchId||null,otherId:f.otherId||null,
      environmentId:f.action==='place'||(f.action==='identity' && f.mode==='local')?f.environmentId||null:null})
    modal.value?.close()
    form.value=undefined
    await read()
    if(f.action==='prototype'||f.action==='version') {
      search.value=''; filter.value='';detail.value=''; choose(result.id)
    }
    feedback.value=f.action==='apply'?'已更新选中的 '+f.selected.length+' 个实例。':'已保存'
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
          <button data-return @click="choose()">全部角色</button><ChevronRight/>
          <button v-if="card.prototypeId" data-parent @click="choose(card.prototypeId)">{{ latest(card.prototypeId).name }}</button>
          <span>{{ card.worldId?'世界版本':'角色原型' }}</span>
        </div>
        <div v-else class="line">
          <button :aria-pressed="!versions" @click="versions=false"><BookUser/>按原型</button>
          <button :aria-pressed="versions" data-versions @click="versions=true"><Layers/>全部版本</button>
          <select v-if="versions" v-model="filter" aria-label="筛选世界">
            <option value="">全部世界</option>
              <option v-for="w in worlds" :value="w.id" :key="w.id">{{ w.settings.name }} · {{ tag(w.id) }}{{ w.archived?'（归档）':'' }}</option>
          </select>
          <select v-model="detail" aria-label="筛选详细程度"><option value="">全部档位</option>
            <option v-for="(title,key) in levels" :value="key" :key="key">{{title}}</option></select>
          <button @click="compact=!compact">{{compact?'立绘卡片':'紧凑列表'}}</button>
          <label class="search"><Search/><input type="search" v-model="search" placeholder="搜索角色名称" aria-label="搜索角色名称"/></label>
        </div>
        <div class="line">
          <span role="status">{{ loading?'正在加载…':feedback }}</span>
          <button :disabled="loading || busy" @click="refresh">刷新</button>
          <button v-if="!identity && !card" class="primary" data-create-person @click="start('prototype')"><Plus/>创建角色</button>
        </div>
      </div>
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
          <Wardrobe :key="focused?.id??card.id" :id="focused?.id??card.id" :name="focused?name(focused):info.name"
            :branch="focused?.branchId" :items="looks(focused?.id??card.id)" :revision="data.revision"
            :parent="looks(focused?card.id:card.prototypeId??'')[0]" :readonly="target?.archived" @saved="read"/>
          <section class="sheet">
          <div v-if="focused" class="line">
            <button @click="focus()">返回世界版本</button>
            <select :value="focused.id" aria-label="切换分支实例" data-instance-choice @change="focus(($event.target as HTMLSelectElement).value)">
              <option v-for="i in placed" :key="i.id" :value="i.id">{{branch(i.branchId)?.name}} · {{name(i)}} · {{tag(i.id)}}</option>
            </select>
          </div>
          <div class="line">
          <ZoomImage v-if="avatar(looks(focused?.id??card.id)[0])" :id="avatar(looks(focused?.id??card.id)[0])!" title="人物头像" class="round"/>
          <div class="grow" v-if="displayed">
            <small>{{ target?.settings.name??'原型' }} · 第 {{ displayed.number }} 版 · {{levels[displayed.level]}} · {{ tag(card.id) }} {{ target?.archived?'· 已归档':'' }}</small>
            <h2 data-card-title>{{ focused?name(focused):info.name }}</h2>
            <small>{{focused?'分支身份 · '+displayed.name:target?'世界版本 · '+latest(card.prototypeId!).name:'角色原型'}} · 作者管理</small>
          </div>
          </div>
          <div v-if="!target?.archived && !focused" class="line">
            <button data-edit-card @click="start('edit')"><Pencil/>编辑设定</button>
            <button v-if="active.length" data-version :class="{primary:!target}" @click="start('version')">
              {{ target?'复制为新版本':'建立世界版本' }}</button>
            <button v-if="target?.branches.length" data-place class="primary" @click="start('place')"><Plus/>加入分支</button>
          </div>
          <Knowledge v-if="focused && target && connected && !failure && !error && !loading"
            :key="[context,contextBranch,focused.id,data.revision].join('/')" :revision="data.revision"
            :world="target.id" :branch="focused.branchId" :subject="focused.id" :members="members" :readonly="target.archived"
            :receivers="data.receivers" :fragments="fragments(focused.cardRevisionId!)"
            :grants="data.disclosures.filter(g=>g.subjectId===focused!.id)" @saved="read"/>
          <div class="line sheet-tabs">
            <button v-for="tab in ['档案','关系','外观','状态','记忆','日程']" :key="tab"
              :aria-pressed="panel===tab" @click="panel=tab">{{tab}}</button>
          </div>
          <template v-if="panel==='档案' && displayed">
            <div class="bio" v-for="f in fragments(displayed.id).filter(x=>x.text)" :key="f.id">
              <div><b>{{groups[f.section]}}</b><small>{{visibility[f.visibility]}} · {{f.providerId?(data.receivers.find(r=>r.id===f.providerId && r.revision===f.providerRevision)?.name??'服务授权失效'):'仅本地'}}</small></div>
              <p>{{f.text}}</p>
            </div>
            <p v-if="!fragments(displayed.id).some(x=>x.text)">尚未填写档案，可从一句灵感开始。</p>
          </template>
          <p v-else-if="panel==='关系'">{{focused?'下方显示这个实例的初始关系。':'初始关系按分支保存，请选择世界版本和分支实例。'}}</p>
          <p v-else-if="panel==='外观'">点击立绘查看原图，点击缩略图切换。只更改当前对象的展示，档案与关系保持不变。</p>
          <p v-else>{{panel}}尚未开放。当前可管理静态档案和初始关系。</p>
        <template v-if="!card.worldId">
          <h2>世界版本 · {{ versionList(card.id).length }}</h2>
          <p>每个版本独立保存。修改原型不会改动已有版本。</p>
          <button v-if="!active.length" class="primary" @click="$emit('worlds')">前往世界页创建世界</button>
          <div class="grid">
            <button class="tile" v-for="v in versionList(card.id)" :key="v.id" @click="choose(v.id)">
              <small>{{ world(v.worldId)?.settings.name }} · {{ tag(v.id) }} {{ world(v.worldId)?.archived?'· 已归档':'' }}</small>
              <h3>{{ latest(v.id).name }}</h3><p>{{ latest(v.id).text }}</p>
            </button>
          </div>
        </template>
        <template v-else>
          <div class="line spread"><h2>{{focused?'当前分支实例':'分支实例 · '+placed.length}}</h2>
            <button v-if="!focused && outdated.length && !target?.archived" data-apply @click="start('apply')">对比并应用新版（{{ outdated.length }}）</button></div>
          <p v-if="!target?.branches.length">先在世界详情中添加创作或生活分支。</p>
          <p v-else-if="!focused">同一分支可以加入多个实例。名称、经历和关系各自独立，设定更新需手动应用。</p>
          <div class="grid">
            <article v-for="i in (focused?[focused]:placed)" :key="i.id" data-instance>
              <small>{{ branch(i.branchId)?.name }} · {{ branch(i.branchId)?.environments.find(e=>e.id===i.environmentId)?.source.name??'创作' }}
                · {{ tag(i.id) }}</small>
              <div class="line spread"><h3>{{ name(i) }}</h3><span class="badge" :class="{old:pinned(i).id!==info.id}">第 {{ pinned(i).number }} 版</span></div>
              <button v-if="!focused" @click="focus(i.id)" data-focus>查看档案与换装</button>
              <p>{{ i.notes||'暂无分支备注' }}</p>
              <div v-for="r in links(i.id)" :key="r.id" class="relation">
                <small>{{ r.kind==='fact'?'关系事实':'单向态度' }} · {{ label(byId(r.fromId)) }} → {{ label(byId(r.toId)) }}</small>
                <p>{{ r.description }}</p>
                <button v-if="!target?.archived" @click="start('editRelation',byId(r.fromId),r)">修改关系</button>
              </div>
              <div v-if="!target?.archived" class="line">
                <button data-edit-instance @click="start('instance',i)">编辑实例</button>
                <button data-relation @click="start('relation',i)">添加关系</button>
              </div>
            </article>
          </div>
        </template>
          </section>
        </div>
      </template>
      <template v-else>
        <div class="people-empty" v-if="!catalog.length">
          <img src="./horizon.svg" alt="">
          <h2>{{ cards.length?'没有匹配的角色':'还没有角色' }}</h2>
          <p>{{ cards.length?'切换视图或调整筛选条件。':'从一句灵感、一张立绘或一个名字开始。之后可为不同世界写下各自的故事。' }}</p>
        </div>
        <template v-else>
          <h2>{{ versions?'世界版本':'角色原型' }} · {{ catalog.length }}</h2>
          <div class="gallery" :class="{compact}">
            <button class="tile" data-card v-for="c in catalog" :key="c.id" @click="choose(c.id)">
              <img class="mini" v-if="portrait(looks(c.id)[0])" :src="'/api/images/'+(compact?avatar:portrait)(looks(c.id)[0])+'?small=true'" loading="lazy" alt="角色立绘"/>
              <div v-else class="mini letter">{{ Array.from(latest(c.id).name)[0] }}</div>
              <div class="caption">
              <h3>{{ latest(c.id).name }}</h3>
              <small>{{levels[latest(c.id).level]}} · </small>
              <small>{{ c.worldId?world(c.worldId)?.settings.name:versionList(c.id).length+' 个世界版本' }} · {{ tag(c.id) }} {{ world(c.worldId)?.archived?'· 已归档':'' }}</small>
              </div>
            </button>
          </div>
        </template>
      </template>
    </template>
    <dialog ref="modal" :class="{wide:form?.archive || form?.action==='apply'}" aria-labelledby="person-title" @cancel.prevent="close">
      <form v-if="form && data" @submit.prevent="save">
        <fieldset :disabled="busy">
          <h2 id="person-title">{{ actions[form.action] }}</h2>
          <p v-if="form.branchId">{{ currentBranch?.world.settings.name }} · {{ currentBranch?.name }}</p>
          <label v-if="form.action==='version'">目标世界
            <select required data-target v-model="form.worldId">
              <option v-for="w in active" :key="w.id" :value="w.id">{{ w.settings.name }} · {{ tag(w.id) }}</option>
            </select>
          </label>
          <label v-if="form.action==='place'">目标分支
            <select data-destination required v-model="form.branchId" @change="setEnvironment">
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
          <template v-if="form.action==='apply' && info">
            <div class="compare"><small>新版 · 第 {{ info.number }} 版</small><h3>{{ info.name }}</h3></div>
            <p>保留别名、备注、关系和外观。指定知情只随原稿保留，新稿需重新披露。未选实例保留原稿。</p>
            <label v-for="i in outdated" :key="i.id" class="compare" >
              <span class="line"><input data-select type="checkbox" v-model="form.selected" :value="i.id"/>
                {{ branch(i.branchId)?.name }} · {{ name(i) }} · {{ tag(i.id) }}</span>
              <small>原稿 · 第 {{ pinned(i).number }} 版 · {{ pinned(i).name }}</small>
              <span>{{levels[pinned(i).level]}} → {{levels[info.level]}} · {{differences(fragments(pinned(i).id),fragments(info.id)).join('、')||'各组内容和权限相同'}}</span>
              <small v-if="data.disclosures.some(d=>d.subjectId===i.id)">此实例已有指定披露。更新后请重新核对知情人。</small>
              <div class="pair">
                <div v-for="r in [pinned(i),info]" :key="r.id"><b>{{r===info?'新版':'原稿'}} · {{r.name}}</b>
                  <div v-for="f in fragments(r.id).filter(x=>x.text)" :key="f.id">
                    <small>{{groups[f.section]}} · {{visibility[f.visibility]}} · {{f.providerId?(data.receivers.find(v=>v.id===f.providerId && v.revision===f.providerRevision)?.name??'授权失效'):'仅本地'}}</small>
                    <p>{{f.text}}</p>
                  </div>
                </div>
              </div>
            </label>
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
            <p v-if="form.action==='edit'">{{ target?'正在编辑「'+target.settings.name+'」的世界版本，已有实例保持原稿。':'正在编辑角色原型，不改动已有世界版本。' }}</p>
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
              <input type="text" data-name maxlength="80" v-model="form.name" :placeholder="form.action==='prototype'?'有灵感或立绘时可稍后命名':''" :required="!['prototype','place','instance'].includes(form.action)"/>
            </label>
            <label v-if="form.action==='identity'" class="line"><input type="checkbox" data-use-text v-model="form.useText"/>继承全局简介</label>
            <ImageField v-if="form.action==='prototype'" label="初始立绘" v-model="form.portrait" @busy="uploading=$event"/>
            <ProfileEditor v-if="form.archive" :archive="form.archive" :copy="form.action==='version'"
              :source="form.action==='prototype'?[]:fragments(info?.id)" :receivers="data.receivers"/>
            <label v-else-if="!form.useText">{{ ['place','instance'].includes(form.action)?'分支备注':'简介' }}
              <textarea data-text maxlength="6000" rows="4" v-model="form.text" placeholder="选填，仅保存在本机" />
            </label>
          </template>
          <div class="line end">
            <p v-if="issue" role="alert" class="grow">{{ issue }}</p>
            <button type="button" @click="close">取消</button>
            <button class="primary" data-save-person :disabled="uploading || !connected || (form.action==='apply' && !form.selected.length) ||
              (form.action==='relation' && !peers.length)">{{ busy?'保存中…':form.action==='apply'?'确认应用':'保存' }}</button>
          </div>
        </fieldset>
      </form>
    </dialog>
  </div>
</template>
<style scoped src="./people.css"></style>
