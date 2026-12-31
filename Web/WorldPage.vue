<script setup lang="ts">
import { computed, nextTick, ref, watch } from 'vue'
import CreationStudio from './CreationStudio.vue'
import ExampleDialog from './ExampleDialog.vue'
import ArchiveDialog from './ArchiveDialog.vue'
import { Sparkles, Archive, ArrowLeft, Check, Clock3, Copy, Globe, Network, Pencil, Plus, RotateCcw, Search, Star, Trash2, X } from '@lucide/vue'
import ImageField from './ImageField.vue'
import { api, connected } from './service'
import { legacy, type World, type Branch } from './context'
import type { initial, WorldDraft } from './layout'

const props=defineProps<{worlds:World[];current?:World;ui:ReturnType<typeof initial>;
  background?:{id:string;worldId:string;mode:string;offline:string};clockStatus:string;
  loading:boolean;error:string;refresh:()=>Promise<void>;prepareArchive:()=>Promise<boolean>}>()
const emit=defineEmits<{open:[id:string|number,branch?:string];launch:[id:number];beginPerson:[];chat:[id:string];clock:[id:string];life:[id:string]}>()
const occupants=ref<Record<string,{name:string;environment:string|null;shared:string[]}[]>>({})
watch(()=>props.current,async world=>{
  occupants.value={}
  if(!world?.isSpace || world.archived)return
  for(const b of world.branches){
    try{
      const plan=await api('groups/cross?path=reuse&world='+world.id+'&branch='+b.id)
      if(props.current!==world)return
      occupants.value[b.id]=[...plan.people.filter((p:{existing:boolean})=>p.existing),
        {name:'我 · '+plan.me.name,environment:plan.home,shared:plan.shared}]
    }catch{if(props.current!==world)return}
  }
},{immediate:true})
const filters=['全部世界','最近使用','主世界','平行世界','跨界空间','已归档']
const filter=ref(0)
const search=ref('')
const visible=computed(()=>{
  const words=search.value.trim().toLocaleLowerCase()
  const result=props.worlds.filter(w=>w.archived===(filter.value===5) &&
    w.settings.name.toLocaleLowerCase().includes(words) &&
    [true,props.ui.recent.includes(w.id),w.isMain,!!w.source,w.isSpace,true][filter.value])
  return filter.value===1 ? result.sort((a,b)=>props.ui.recent.indexOf(a.id)-props.ui.recent.indexOf(b.id)) : result
})
const active=computed(()=>props.worlds.filter(w=>!w.archived))
const sources=computed(()=>active.value.filter(w=>!w.isSpace))
const currentBranch=computed(()=>props.current?.branches.find(b=>b.id===props.ui.objects[props.current!.id]?.branch))
const studio=ref<InstanceType<typeof CreationStudio>>()
async function created(id:string) {
  await props.refresh()
  emit('open',id)
  await nextTick()
  notice.value='世界已保存，可继续编辑设定或手动添加分支。'
}
const form=ref<WorldDraft>()
const dialog=ref<HTMLDialogElement>()
const saving=ref(false), uploading=ref(false)
const failure=ref('')
const conflict=ref(false)
const notice=ref('')
const example=ref<InstanceType<typeof ExampleDialog>>()
function visit(world:string,branch:string,group:string|null){
  if(group)emit('chat',group)
  else emit('open',world,branch)
}
const archive=ref<InstanceType<typeof ArchiveDialog>>()
function manage(action:'archive'|'restore'|'delete'){
  const w=props.current
  if(!w || props.error || !connected.value)return
  archive.value?.open('world',w.id,action,w.isSpace?'跨界空间':'世界')
}
async function applied({action,id}:{action:string;id:string}){
  await props.refresh()
  if(props.error)return
  if(action==='delete'){
    filter.value=0
    search.value=''
    if(props.ui.active===0)notice.value='已永久删除世界。'
  }else if(props.current?.id===id){
    if(action==='restore')filter.value=0
    notice.value=action==='archive'?'已归档，可在世界列表的「已归档」中找回。':'已恢复。独立归档的人物和会话仍需分别恢复。'
  }
}
const labels:Record<string,string>={create:'创建世界',edit:'编辑世界',copy:'复制世界',branch:'添加分支',
  clone:'复制分支',default:'设为默认分支',notes:'复制旧随手记'}
const target=computed(()=>props.worlds.find(w=>w.id===form.value?.worldId))
const originBranch=computed(()=>target.value?.branches.find(b=>b.id===form.value?.branchId))
const legacyNotes=computed(()=>Object.keys(props.ui.drafts).filter(k=>k.split('/')[1].startsWith('demo-') && props.ui.drafts[k].text))
const note=ref('')
const destination=ref('')
const destBranch=ref('')
const destinationWorld=computed(()=>active.value.find(w=>w.id===destination.value))
function noteTitle(key:string) {
  const [page,id,branch]=key.split('/')
  const w=legacy.find(w=>w.id===id)
  return [w?.name,w?.branches.find(b=>b.id===branch)?.name,['世界','角色','小说','聊天','记忆','设置'][+page]].join(' · ')
}
const editing=computed(()=>['create','edit','copy','branch','clone'].includes(form.value?.action??''))
function hue(w:World) {
  const tint=w.isSpace ? -18 : w.source ? 46 : w.isMain ? 0 : parseInt(w.id.slice(-2),16)%70-42
  return { '--tint': tint+'deg', '--mirror': w.source?'-1':'1' }
}
function focusDialog() {
  conflict.value=false
  failure.value=''
  notice.value=''
  dialog.value?.showModal()
  void nextTick(()=>dialog.value?.querySelector<HTMLInputElement>('input[type=text]')?.focus())
}
function start(action:string,w?:World,b?:Branch) {
  if (props.ui.worldDraft && ['create','edit','copy','branch','clone'].includes(action)) {
    form.value=props.ui.worldDraft
    focusDialog()
    failure.value='有一份未完成的编辑，请先保存或放弃这份草稿。'
    return
  }
  const initial:WorldDraft={operationId:crypto.randomUUID(),action,worldId:w?.id,revision:w?.revision,
    peopleRevision:action==='clone'||action==='copy'?w?.peopleRevision:undefined,
    cover:action==='edit'?{id:w?.cover??null}:action==='create'?{id:null}:undefined,
    name:action==='edit'?w!.settings.name:action==='copy'?w!.settings.name.slice(0,75)+' · 副本':
      action==='clone'?b!.name.slice(0,75)+' · 副本':'',
    background:action==='edit'?w!.settings.background:'',rules:action==='edit'?w!.settings.rules:'',
    isMain:action==='edit' && !!w?.isMain,isSpace:w?.isSpace??false,purpose:w?.isSpace?'life':'creation',
    branchId:b?.id,sources:[],includeBranches:false}
  form.value=initial
  if (editing.value) props.ui.worldDraft=initial
  if (action==='notes') {
    note.value=legacyNotes.value[0]
    destination.value=active.value[0]?.id??''
    destBranch.value=''
  }
  focusDialog()
}
function create() { start('create') }
defineExpose({create,resume:(link:import('./creation').DraftLink)=>studio.value?.resume(link.id,link.taskId)})
function dismiss(discard=false) {
  if (saving.value || uploading.value) return
  if (discard && editing.value) props.ui.worldDraft=null
  dialog.value?.close()
  form.value=undefined
}
function transfer() {
  const source=props.ui.drafts[note.value]
  const id=destination.value
  if (!source || !destinationWorld.value) return
  const page=Number(note.value.split('/')[0])
  const key=[page,id,destBranch.value].join('/')
  if (props.ui.drafts[key]?.text) { failure.value='目标已有随手记，请换一个空白分支或手动合并。';return }
  props.ui.drafts[key]={...source}
  dismiss()
  if (page===0) emit('open',id,destBranch.value)
  else { props.ui.views[page]={world:id,branch:destBranch.value,scroll:0};emit('open',page) }
  props.ui.panel=true
}
async function reviewSource() {
  const f=form.value
  if (!f || saving.value || !conflict.value) return
  saving.value=true
  try {
    await props.refresh()
    await nextTick()
    const source=target.value
    if (props.error || props.loading || !source || source.archived || (f.action==='clone' && !originBranch.value)) {
      failure.value='来源暂不可用，请检查世界与分支后重试。'
      return
    }
    Object.assign(f,{operationId:crypto.randomUUID(),revision:source.revision,peopleRevision:source.peopleRevision})
    conflict.value=false
    failure.value='已刷新来源。请核对当前设定、分支和人物范围，再点击复制。'
  } finally { saving.value=false }
}
async function submit() {
  if (!form.value || saving.value || uploading.value || conflict.value) return
  if (form.value.action==='notes') { transfer();return }
  const cmd=form.value
  saving.value=true
  failure.value=''
  try {
    const result:{worldId:string;branchId:string|null}=await api('worlds',cmd)
    if (editing.value) props.ui.worldDraft=null
    await props.refresh()
    dialog.value?.close()
    form.value=undefined
    emit('open',result.worldId, result.branchId??undefined)
    await nextTick()
    notice.value=labels[cmd.action]+'成功'
  } catch (error) {
    conflict.value=error instanceof Error && 'code' in error && error.code==='copy_source_changed'
    failure.value=error instanceof TypeError || error instanceof SyntaxError?'无法确认是否保存，请直接重试原操作。':
      error instanceof Error?error.message:'保存失败，请重试。'
  } finally { saving.value=false }
}
watch(()=>props.ui.active,()=>notice.value='')
function kind(w:World) {
  return [w.isSpace?'跨界空间':'',w.isMain?'主世界':'',w.source?'平行世界':''].filter(Boolean).join(' · ') || '普通世界'
}
</script>

<template>
  <div class="worlds">
    <div v-if="error" class="world-feedback" role="alert">{{ error }}<button @click="refresh">重试加载</button></div>
    <p v-else-if="loading" role="status">正在读取世界…</p>
    <div v-if="ui.worldDraft && !form" class="world-feedback">
      未完成的{{ labels[ui.worldDraft.action] }} · {{ ui.worldDraft.name || '尚未命名' }}
      <button @click="form=ui.worldDraft;focusDialog()">继续编辑</button>
    </div>
    <ExampleDialog ref="example" :prepare="prepareArchive" :refresh="refresh" @visit="visit"/>
    <ArchiveDialog ref="archive" :current="current?.id" :prepare="prepareArchive" @applied="applied" @refresh="refresh"/>
    <CreationStudio ref="studio" kind="world" :search="search" :hide-drafts="!!current || filter===5" :worlds="worlds" @saved="created"/>
    <p v-if="notice" role="status" class="world-success">{{ notice }}</p>
    <template v-if="current">
      <div class="world-tools">
        <button @click="emit('open',0)"><ArrowLeft/>全部世界</button>
        <div class="world-row">
          <template v-if="!current.archived">
          <button data-edit-world @click="start('edit',current)"><Pencil/>编辑</button>
          <button title="创建独立的角色原型，保存后可将人物放入这个世界" @click="emit('beginPerson')"><Plus/>创作角色</button>
          <button data-copy-world @click="start('copy',current)"><Copy/>复制</button>
          <button data-archive-world :disabled="!connected || !!error" @click="manage('archive')"><Archive/>归档</button>
          </template>
          <button v-else data-restore-world :disabled="!connected || !!error" @click="manage('restore')"><RotateCcw/>恢复{{current.isSpace?'空间':'世界'}}</button>
          <button data-delete-world :disabled="!connected || !!error" @click="manage('delete')"><Trash2/>永久删除</button>
        </div>
      </div>
      <div class="world-hero" :class="{space:current.isSpace}" :style="hue(current)">
        <img v-if="current.cover" class="cover-art" :src="'/api/images/'+current.cover" alt="世界封面"/>
        <div>{{ current.archived?'已归档 · ':'' }}{{ kind(current) }} · 设定第 {{ current.settings.number }} 版</div>
        <h2>{{ current.settings.name }}</h2>
        <span v-if="current.source">源自 {{ current.source.name }} · 第 {{ current.source.number }} 版</span>
      </div>
      <div class="world-detail">
        <section>
          <h2>世界背景</h2><p>{{ current.settings.background || '尚未填写世界背景' }}</p>
          <h2>世界规则</h2><p>{{ current.settings.rules || '尚未填写世界规则' }}</p>
        </section>
        <section>
          <div class="world-tools"><h2>分支</h2>
            <button v-if="!current.archived" data-new-branch @click="start('branch',current)"><Plus/>添加分支</button>
          </div>
          <small v-if="current.branches.length">浏览、设为默认或复制分支都不会切换后台。</small>
          <p v-if="!current.branches.length">尚无分支。可以先完善设定，之后按需添加{{ current.isSpace?'生活分支':'创作或生活分支' }}。</p>
          <div v-for="b in current.branches" :key="b.id" class="branch-item" :class="{browsing:currentBranch?.id===b.id}">
            <button class="branch-title" data-branch @click="emit('open',current.id,b.id)">
              <Check v-if="currentBranch?.id===b.id"/>{{ b.name }}
            </button>
            <p>{{ b.purpose==='life'?'生活':'创作 · 冻结' }}{{ b.isDefault?' · 默认':'' }}{{ b.sourceBranchId?' · 独立副本':'' }}{{ currentBranch?.id===b.id?' · 浏览中':'' }}</p>
            <p v-if="!current.archived && background?.id===b.id" class="branch-clock">
              {{clockStatus}} · {{background.mode==='real'?'现实时间':'冻结模式'}} · 离线{{background.offline==='freeze'?'冻结':'推进'}}
            </p>
            <template v-if="current.isSpace">
              <div v-for="env in b.environments" :key="env.id">
                <p>环境 · {{ env.source.name }}（第 {{ env.source.number }} 版）</p>
                <p v-for="(person,index) in occupants[b.id]?.filter(p=>p.environment===env.id)" :key="index">
                  {{person.name}} · {{person.shared.join('、') || '暂无共用会话'}}
                </p>
              </div>
              <p v-for="(person,index) in occupants[b.id]?.filter(p=>!p.environment)" :key="index">
                {{person.name}} · 无本地环境 · {{person.shared.join('、') || '暂无共用会话'}}
              </p>
            </template>
            <div class="world-row" v-if="!current.archived">
              <button v-if="b.purpose==='life'" :data-clock-branch="b.id" aria-haspopup="dialog" @click="emit('clock',b.id)">
                <Clock3/>{{background?.id===b.id?'管理后台时钟':'设置时钟'}}
              </button>
              <button v-if="b.purpose==='life'" :data-life-branch="b.id" aria-haspopup="dialog" @click="emit('life',b.id)">分支生活</button>
              <button v-if="!b.isDefault" data-default-branch @click="start('default',current,b)">设为默认</button>
              <button data-clone-branch @click="start('clone',current,b)">复制分支</button>
            </div>
          </div>
        </section>
      </div>
    </template>
    <div v-else-if="typeof ui.active==='string' && !error && !loading" class="world-feedback">
      原世界暂不可用，已保留随手记。<button @click="emit('open',0)">返回列表</button>
    </div>
    <template v-else-if="ui.active===0 && !error && !loading">
      <div v-if="worlds.length" class="world-tools">
        <div class="world-row filters">
          <button v-for="(label,i) in filters" :key="label" :data-archived-world="i===5?'':undefined" :aria-pressed="filter===i" @click="filter=i">{{ label }}</button>
        </div>
        <div class="world-row">
          <button data-examples :disabled="!connected" @click="example?.open()"><Globe/>九州仙途示例</button>
          <button data-ai-world class="world-idea" @click="studio?.open()"><Sparkles/>从灵感创建</button>
        </div>
        <label class="world-search"><Search/><input type="search" placeholder="搜索世界名称" aria-label="搜索世界名称" v-model="search"/></label>
      </div>
      <div v-if="visible.length" class="world-grid">
        <button class="world-card" v-for="w in visible" :key="w.id" :style="hue(w)" :class="{space:w.isSpace}"
          :title="w.settings.name" @click="emit('open',w.id)">
          <span class="world-badge"><Network v-if="w.isSpace"/><Star v-else-if="w.isMain"/><Globe v-else/>{{ kind(w) }}</span>
          <span v-if="!w.archived && background?.worldId===w.id" class="world-badge clock-badge"><Clock3/>{{clockStatus}}</span>
          <img v-if="w.cover" loading="lazy" class="cover-art" :src="'/api/images/'+w.cover+'?small=true'" alt="世界封面"/>
          <span class="world-name">{{ w.settings.name }}</span>
          <span>{{ w.branches.length }} 条分支{{ w.archived?' · 已归档':'' }}</span>
        </button>
      </div>
      <div v-else-if="!worlds.length && !search && !filter" class="empty world-empty">
        <img src="./horizon.svg" alt="">
        <h2>从一个世界开始</h2>
        <p>先给世界取个名字，也可以先写一个人物。<br>手写和本地示例都无需配置模型。</p>
        <div class="world-row start-world">
          <button data-new-world class="world-primary" @click="create"><Plus/>创建第一个世界</button>
          <button data-begin-person @click="emit('beginPerson')"><Pencil/>先写一个角色</button>
        </div>
        <div class="world-row start-world">
          <button data-examples class="world-idea" :disabled="!connected" @click="example?.open()"><Globe/>体验「九州仙途」</button>
          <button data-ai-world class="world-idea" @click="studio?.open()"><Sparkles/>从灵感构思世界</button>
        </div>
        <div class="guide" v-if="ui.welcome">
          <button @click="emit('launch',1)">浏览角色图鉴</button><button @click="emit('launch',5)">了解模型与费用</button>
          <button @click="ui.welcome=false">隐藏引导</button>
        </div>
      </div>
      <div v-else class="empty world-empty"><h2>{{ filter===5 && !search?'还没有归档世界':'没有符合条件的世界' }}</h2>
        <button @click="filter=0;search=''">查看全部世界</button>
      </div>
      <button v-if="legacyNotes.length" class="world-legacy" data-old-notes @click="start('notes')">旧示例随手记 · {{ legacyNotes.length }} 份</button>
    </template>
    <dialog class="world-dialog" ref="dialog" aria-labelledby="world-action-title" @cancel.prevent="dismiss()">
      <form v-if="form" @submit.prevent="submit" @keydown.ctrl.s.prevent="submit">
        <div class="world-tools">
          <h2 id="world-action-title">{{ labels[form.action] }}</h2>
          <button type="button" aria-label="关闭" @click="dismiss()"><X/></button>
        </div>
        <fieldset :disabled="saving">
          <div v-if="form.action==='notes'" class="world-fields">
            <label>旧示例随手记<select v-model="note"><option v-for="key in legacyNotes" :key="key" :value="key">{{ noteTitle(key) }}</option></select></label>
            <p>{{ ui.drafts[note]?.text }}</p>
            <template v-if="active.length">
              <label>复制到<select v-model="destination" @change="destBranch=''"><option v-for="w in active" :key="w.id" :value="w.id">{{ w.settings.name }}</option></select></label>
              <select aria-label="目标分支" v-model="destBranch"><option value="">世界概览</option>
                <option v-for="b in destinationWorld?.branches" :key="b.id" :value="b.id">{{ b.name }}</option>
              </select>
              <p>保留原稿，只复制到同一页面的空白随手记。</p>
            </template>
            <p v-else>创建世界后可以复制这份随手记。原稿已保留。</p>
          </div>
          <template v-else-if="editing">
            <div v-if="form.action==='create'" class="world-row">
              <button type="button" :aria-pressed="!form.isSpace" @click="form.isSpace=false;form.sources=[]"><Globe/>普通世界</button>
              <button type="button" data-space :aria-pressed="form.isSpace" @click="form.isSpace=true"><Network/>跨界空间</button>
            </div>
            <label v-if="form.action==='branch' && !form.isSpace">用途
              <select data-purpose v-model="form.purpose"><option value="creation">创作 · 默认冻结</option><option value="life">生活</option></select>
            </label>
            <label>{{ ['clone','branch'].includes(form.action)?'分支名称':'世界名称' }}
              <input type="text" required data-world-name v-model="form.name" maxlength="80" placeholder="输入名称"/>
            </label>
            <template v-if="['create','edit'].includes(form.action)">
              <ImageField v-if="form.cover" label="世界封面" v-model="form.cover.id" @busy="uploading=$event"/>
              <label>世界背景<textarea data-world-background v-model="form.background" maxlength="20000" placeholder="时代、地理、势力与历史…"/></label>
              <label>世界规则<textarea data-world-rules v-model="form.rules" maxlength="20000" placeholder="这个世界遵循哪些规则？"/></label>
            </template>
            <label v-if="['create','copy','edit'].includes(form.action)" class="world-check"><input type="checkbox" data-main-world v-model="form.isMain"/>标记为主世界</label>
            <template v-if="form.isSpace && ['create','branch'].includes(form.action)">
              <p>选择来源世界，按当前设定建立独立生活环境。{{ form.action==='create'?'不选则暂不创建分支。':'至少选择一个来源。' }}</p>
              <label v-for="w in sources" :key="w.id" class="world-check"><input type="checkbox" data-env v-model="form.sources" :value="w.settings.id"/>{{ w.settings.name }} · 第 {{ w.settings.number }} 版</label>
            </template>
            <template v-if="form.action==='copy'">
              <p>复制「{{ target?.settings.name }}」第 {{ target?.settings.number }} 版的背景与规则。副本可独立修改，不带入随手记。</p>
              <label class="world-check"><input data-include type="checkbox" v-model="form.includeBranches"/>同时复制人物版本、{{ target?.branches.length }} 条分支及其环境、实例、关系与身份覆盖</label>
            </template>
            <p v-if="form.action==='branch'">同用途的第一条分支自动设为默认。添加后仅切换浏览对象。</p>
            <p v-if="form.action==='clone'">从「{{ originBranch?.name }}」复制环境、人物实例、关系与身份覆盖。保留原分支的环境设定版本和人物修订，不复制随手记。</p>
            <p v-if="form.action==='clone' || (form.action==='copy' && form.includeBranches)">
              <span v-for="b in (form.action==='clone' && originBranch ? [originBranch] : target?.branches)" :key="b.id">
                {{ b.name }} · {{ b.purpose==='creation'?'创作':'生活' }}<span v-for="e in b.environments" :key="e.id"> · {{ e.source.name }} 第 {{ e.source.number }} 版</span><br>
              </span>
            </p>
          </template>
          <p v-else>将「{{ originBranch?.name }}」设为该用途的默认分支。其他分支和随手记保持不变。</p>
          <p role="alert" v-if="failure">{{ failure }}</p>
          <div class="world-row world-end">
            <button type="button" @click="dismiss(true)">{{ editing?'放弃草稿':'取消' }}</button>
            <button v-if="editing" type="button" @click="dismiss()">稍后继续</button>
            <button v-if="conflict" type="button" data-review-source class="world-primary" @click="reviewSource">重新核对来源</button>
            <button v-else type="submit" data-save-world class="world-primary" :disabled="uploading || form.action==='notes' && !active.length">{{ saving?'保存中…':form.action==='edit'?'保存修改':labels[form.action] }}</button>
          </div>
        </fieldset>
      </form>
    </dialog>
  </div>
</template>
<style scoped src="./worlds.css"></style>
