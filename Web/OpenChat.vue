<script setup lang="ts">
import {computed,ref,watch} from 'vue'
import {MessagesSquare,X} from '@lucide/vue'
import type {World} from './context'
import {api} from './service'

type Card={id:string;worldId:string|null;prototypeId:string|null}
type Person={id:string;branchId:string;cardRevisionId:string|null;alias:string|null}
const props=defineProps<{card:Card;instance?:Person;worlds:World[];context?:string;branch?:string
  data:{revision:string;cards:Card[];instances:Person[];profile:{nickname:string}
    revisions:{id:string;cardId:string;name:string;number:number}[]}}>()
const emit=defineEmits<{open:[id:string]}>()
const dialog=ref<HTMLDialogElement>(), issue=ref(''), busy=ref(false)
const world=ref(''),branch=ref(''),version=ref(''),actor=ref(''),environment=ref('')
const label=ref(''),art=ref(false), rooms=ref<{id:string;label:string;actorId:string}[]>([])
const worlds=computed(()=>props.worlds.filter(w=>!w.archived && !w.isSpace && (!props.card.worldId || w.id===props.card.worldId)))
const lives=computed(()=>worlds.value.find(w=>w.id===world.value)?.branches.filter(b=>b.purpose==='life')??[])
const life=computed(()=>lives.value.find(b=>b.id===branch.value))
const versions=computed(()=>props.card.worldId?[props.card]:props.data.cards.filter(c=>c.worldId===world.value && c.prototypeId===props.card.id))
const current=(id:string)=>props.data.revisions.filter(r=>r.cardId===id).sort((a,b)=>b.number-a.number)[0]
const pinned=(p:Person)=>props.data.revisions.find(r=>r.id===p.cardRevisionId)
const people=computed(()=>props.data.instances.filter(i=>i.branchId===branch.value && pinned(i)?.cardId===version.value))
const me=computed(()=>props.data.instances.find(i=>i.branchId===branch.value && !i.cardRevisionId)?.alias || props.data.profile.nickname)
const existing=computed(()=>rooms.value.find(r=>r.actorId===actor.value))
const blocked=computed(()=>busy.value || worlds.value.length>0 && !world.value || lives.value.length>0 && !life.value ||
  versions.value.length>0 && !version.value || !actor.value || actor.value==='new' && !!life.value && !environment.value ||
  !existing.value && !label.value.trim())
function chooseActor(){
  actor.value=people.value.find(i=>i.id===props.instance?.id)?.id ??
    (people.value.length===1?people.value[0].id:people.value.length?'':'new')
  label.value=''
  art.value=false
}
function chooseLife(){
  environment.value=life.value?.environments.length===1?life.value.environments[0].id:''
  chooseActor()
}
function chooseWorld(){
  version.value=versions.value.length===1?versions.value[0].id:''
  branch.value=lives.value.find(b=>b.id===(props.instance?.branchId??props.branch))?.id ??
    (lives.value.length===1?lives.value[0].id:'')
  chooseLife()
}
let last='', operationId=''
async function begin(){
  if(busy.value)return
  issue.value=''
  busy.value=true
  try{
    rooms.value=(await api('chat/list')).items
    world.value=worlds.value.find(w=>w.id===props.context)?.id??(worlds.value.length===1?worlds.value[0].id:'')
    chooseWorld()
    if(existing.value && props.instance) emit('open',existing.value.id)
    else dialog.value?.showModal()
  }catch{issue.value='无法读取会话，请重试。'}
  finally{busy.value=false}
}
defineExpose({begin})
watch(actor,()=>{label.value='';art.value=false})
async function start(){
  if(blocked.value)return
  if(existing.value){emit('open',existing.value.id);return}
  busy.value=true
  const command={revision:props.data.revision,cardId:version.value||props.card.id,worldId:world.value||null,
    branchId:branch.value||null,instanceId:actor.value==='new'?null:actor.value,independent:actor.value==='new' && people.value.length>0,
    environmentId:actor.value==='new'?environment.value||null:null,label:label.value.trim(),showArt:art.value}
  if(last!==JSON.stringify(command)){operationId=crypto.randomUUID();last=JSON.stringify(command)}
  try{emit('open',(await api('chat/open',{...command,operationId})).id)}
  catch(e){issue.value=e instanceof TypeError || e instanceof SyntaxError?'尚未确认是否创建。原样重试可核对结果。':(e as Error).message}
  finally{busy.value=false}
}
</script>
<template>
  <button class="primary" :disabled="busy" data-open-chat @click="begin"><MessagesSquare/>私聊</button>
  <span v-if="issue && !dialog?.open" role="alert">{{issue}}</span>
  <dialog ref="dialog" class="startChat" aria-labelledby="start-chat" @cancel="busy && $event.preventDefault()">
    <div class="bar"><h2 id="start-chat">与人物私聊</h2><button aria-label="关闭" :disabled="busy" @click="dialog?.close()"><X/></button></div>
    <p>本地模拟 · 双方消息长期保存在本机。这里的选择不会切换后台分支。</p>
    <fieldset :disabled="busy">
      <label v-if="worlds.length">世界<select data-chat-world v-model="world" @change="chooseWorld">
        <option disabled value="">选择世界</option><option v-for="w in worlds" :key="w.id" :value="w.id">{{w.settings.name}} · {{w.id.slice(0,6)}}</option>
      </select></label>
      <p v-else>将建立默认世界。</p>
      <template v-if="world || !worlds.length">
        <label v-if="versions.length">世界人物<select data-chat-version v-model="version" @change="chooseActor">
          <option disabled value="">选择世界人物</option><option v-for="c in versions" :key="c.id" :value="c.id">{{current(c.id).name}} · {{c.id.slice(0,6)}}</option>
        </select></label>
        <p v-else>将从原型复制文字和外观，建立世界版本。档案按未分类、仅本地处理，不继承关系和披露。</p>
        <label v-if="lives.length">生活分支<select data-chat-branch v-model="branch" @change="chooseLife">
          <option disabled value="">选择生活分支</option><option v-for="b in lives" :value="b.id" :key="b.id">{{b.name}} · {{b.id.slice(0,6)}}</option>
        </select></label>
        <p v-else>将建立默认生活分支和我的身份。</p>
        <template v-if="(life || !lives.length) && (version || !versions.length)">
          <label v-if="people.length">人物身份<select data-chat-actor v-model="actor">
            <option disabled value="">选择已有身份或新建</option>
            <option v-for="p in people" :key="p.id" :value="p.id">{{p.alias||pinned(p)?.name}} · 第 {{pinned(p)?.number}} 版 · {{p.id.slice(0,6)}}</option>
            <option value="new">新建独立身份，从陌生人开始</option>
          </select></label>
          <p>我使用「{{me}}」 · {{actor==='new'?'将建立独立人物身份，从陌生人开始。':'沿用原身份。复制分支也可能保留关系与披露。'}}</p>
          <label v-if="actor==='new' && life && life.environments.length>1">生活环境<select v-model="environment">
            <option disabled value="">选择环境</option><option v-for="e in life.environments" :value="e.id" :key="e.id">{{e.source.name}} · 第 {{e.source.number}} 版</option>
          </select></label>
          <p v-if="existing">将继续与「{{existing.label}}」的私聊，历史和草稿保留。</p>
          <template v-else-if="actor">
            <label>聊天称呼<input data-chat-label v-model="label" maxlength="80" placeholder="只填写双方知道的称呼，如「药商」"></label>
            <label class="consent"><input type="checkbox" data-chat-art v-model="art">允许在私聊中展示此身份当前和今后的头像与立绘</label>
          </template>
        </template>
      </template>
    </fieldset>
    <p v-if="issue" role="alert">{{issue}}</p>
    <div class="bar"><button :disabled="busy" @click="dialog?.close()">取消</button>
      <button data-confirm-chat class="primary" :disabled="blocked" @click="start">{{existing?'继续私聊':'确认并开始私聊'}}</button></div>
  </dialog>
</template>
<style scoped>
.startChat{width:min(520px,94vw);max-height:90vh;border:1px solid var(--control);color:var(--ink);background:var(--raised);border-radius:14px;padding:22px;overflow:auto}
.startChat::backdrop{background:#080914ad}
.bar,label,.consent{display:flex;align-items:center;justify-content:space-between;gap:10px}
.bar h2{margin:0;font-size:19px}
fieldset{padding:0;min-width:0;margin:14px 0 20px;display:grid;gap:12px;border:none}
.startChat p{color:var(--secondary);margin:10px 0 0;overflow-wrap:anywhere}
.startChat p[role=alert]{color:var(--warn)}
label>select,label>input:not([type=checkbox]){min-width:0;width:76%;padding:9px;background:var(--input);border:1px solid var(--control)}
label.consent{justify-content:flex-start;cursor:pointer}
</style>
