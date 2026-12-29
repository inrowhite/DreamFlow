<script setup lang="ts">
import { computed, ref, watch, onBeforeUnmount } from 'vue'
import { ArrowLeft, Check, Eye, EyeOff, LockKeyhole } from '@lucide/vue'
import { api } from './service'
import { groups,type Fragment,type Disclosure,type Receiver,type Section } from './profiles'

const props=defineProps<{revision:string;subject:string;branch:string;world:string;fragments:Fragment[];
  scope:string;grants:Disclosure[];members:{id:string;label:string;detail:string;photo?:string|null;archived?:boolean}[];
  receivers:Receiver[];readonly?:boolean;hasUpdate:boolean}>()
const emit=defineEmits<{saved:[fragment:string];addMember:[fragment:string];resolve:[]}>()
const selected=ref<string[]>([props.subject]), target=ref(''), audit=ref(false)
const visible=ref<{section:Section;text:string}[]>([]), excluded=ref<{fragmentId:string;reason:string}[]>([])
const preview=ref<HTMLDialogElement>(), editor=ref<HTMLDialogElement>()
const error=ref(''), saving=ref(false), loading=ref(false), confirmed=ref(false)
const fragment=ref(''), viewer=ref(''), excerpt=ref(''), op=ref('')
const checked=ref(false), revoking=ref(false)
const eligible=computed(()=>props.fragments.filter(f=>f.text && ['private','author'].includes(f.visibility)))
const active=computed(()=>eligible.value.find(f=>f.id===fragment.value))
const prior=computed(()=>props.grants.find(g=>g.fragmentId===fragment.value && g.viewerId===viewer.value))
const label=(id:string)=>props.members.find(m=>m.id===id)?.label
const actor=computed(()=>props.members.find(m=>m.id===props.subject))
const recipients=computed(()=>props.members.filter(m=>!m.archived && (m.id!==props.subject || active.value?.visibility==='author' ||
  props.grants.some(g=>g.fragmentId===fragment.value && g.viewerId===m.id))))
const selfPrivate=computed(()=>active.value?.visibility==='private' && viewer.value===props.subject)
const validExcerpt=computed(()=>!!excerpt.value.trim() && !!active.value?.text.includes(excerpt.value))
const ready=computed(()=>!!active.value && !!viewer.value && (revoking.value?!!prior.value:validExcerpt.value && !selfPrivate.value))
let serial=0
function clear() {
  serial++
  checked.value=false
  visible.value=[]
  excluded.value=[]
  loading.value=false
  error.value=''
}
onBeforeUnmount(clear)
watch([selected,target,audit],clear,{deep:true,flush:'sync'})
function resetChoice(){
  revoking.value=false
  confirmed.value=false
  excerpt.value=prior.value?.excerpt??active.value?.text??''
  error.value=''
  op.value=crypto.randomUUID()
}
watch(viewer,resetChoice,{flush:'sync'})
watch([excerpt,revoking],()=>{confirmed.value=false;error.value='';op.value=crypto.randomUUID()},{flush:'sync'})
function choose(id:string){
  fragment.value=id
  viewer.value=''
  resetChoice()
}
function start(id?:string) {
  if(props.readonly)return
  choose(id??eligible.value[0]?.id??'')
  editor.value?.showModal()
  if(editor.value)editor.value.scrollTop=0
}
defineExpose({start,openPreview})
async function disclose() {
  if(saving.value || props.readonly || !ready.value || !confirmed.value) return
  saving.value=true
  error.value=''
  try {
    await api('people',{operationId:op.value,action:'disclose',revision:props.revision,branchId:props.branch,id:props.subject,
      otherId:viewer.value,fragmentId:fragment.value,text:revoking.value?'':excerpt.value,mode:'confirm'})
    editor.value?.close()
    emit('saved',fragment.value)
  } catch(e){error.value=e instanceof TypeError?'保存结果未知，请重试原操作。':(e as Error).message}
  finally {saving.value=false}
}
function openPreview() {
  clear()
  selected.value=[props.subject]
  target.value=''
  audit.value=false
  preview.value?.showModal()
  void show()
}
async function show(){
  clear()
  const id=serial
  const input={revision:props.revision,subjectId:props.subject,branchId:props.branch,worldId:props.world,
    viewers:selected.value.slice(),providerId:target.value||null}
  loading.value=true
  try{
    const content=await api('people/preview',input)
    if(id!==serial) return
    const reasons=audit.value?await api('people/review',input):[]
    if(id===serial){visible.value=content;excluded.value=reasons;checked.value=true}
  } catch(e){if(id===serial)error.value=(e as Error).message}
  finally {if(id===serial) loading.value=false}
}
</script>
<template>
  <div class="line access">
    <button data-preview class="outline" @click="openPreview"><Eye/>知情预览</button>
    <dialog ref="editor" class="privacy" aria-label="指定知情人" @cancel="saving && $event.preventDefault()">
      <fieldset :disabled="saving">
        <div class="line spread">
          <button data-close-secret @click="editor?.close()"><ArrowLeft/>返回档案</button>
          <small class="line author"><LockKeyhole/>作者管理</small>
        </div>
        <div class="subhead line">
          <img v-if="actor?.photo" class="face big" :src="'/api/images/'+actor.photo+'?small=true'" alt=""/>
          <div class="grow"><h2>秘密与知情</h2><small>{{actor?.label}} · {{scope}}</small></div>
          <button class="outline" @click="openPreview"><Eye/>知情预览</button>
        </div>
        <div class="layout" v-if="eligible.length">
          <div class="secret-list">
            <h3>选择一条设定</h3>
            <button v-for="f in eligible" :key="f.id" :aria-pressed="fragment===f.id"
              :data-item="f.visibility" @click="choose(f.id!)">
              <span class="line"><Eye v-if="f.visibility==='private'"/><EyeOff v-else/>
                {{f.visibility==='private'?'本人知道':'仅作者设定'}} · {{groups[f.section]}}
                <Check v-if="fragment===f.id"/></span>
              <span class="secret-text">{{f.text}}</span>
              <small>{{grants.filter(g=>g.fragmentId===f.id && g.viewerId!==subject).length}} 人已获告知
                {{f.visibility==='author'?(grants.some(g=>g.fragmentId===f.id && g.viewerId===subject)?' · 本人已获告知':' · 本人尚不知道'):''}}</small>
            </button>
            <small>只更改本分支人物知道的内容，不会授权任何在线服务接收资料。</small>
          </div>
          <div v-if="active" class="grant">
            <div>
              <div class="line spread"><h3>让谁知道这段话？</h3>
                <button data-add-viewer @click="editor?.close();emit('addMember',fragment)">加入其他人物</button></div>
              <div class="recipients" v-if="recipients.length">
                <label v-for="m in recipients" :key="m.id" class="person">
                  <img v-if="m.photo" class="face" :src="'/api/images/'+m.photo+'?small=true'" alt=""/>
                  <span v-else class="face">{{Array.from(m.label)[0]}}</span>
                  <span>{{m.label}}<small>{{m.detail}}</small></span>
                  <input type="radio" data-viewer name="recipient" :value="m.id" v-model="viewer"/>
                </label>
              </div>
              <p v-else>本人已知这条秘密。请先在本分支加入其他人物。</p>
              <div v-for="g in grants.filter(g=>g.fragmentId===fragment)" :key="g.viewerId" class="existing">
                {{label(g.viewerId)}} 已知「{{g.excerpt}}」
              </div>
            </div>
            <label v-if="!revoking && !selfPrivate">对方实际会看到的原文
              <textarea data-excerpt rows="3" v-model="excerpt"/>
              <small v-if="validExcerpt">可删去首尾，只保留一段连续原文。选择人物后请重新核对。</small>
              <small v-else class="author" role="alert">请保留非空且连续的原文，不可拼接或改写。</small>
            </label>
            <small v-if="selfPrivate">本人已知全部秘密，撤销额外告知不会改变这一点。</small>
            <div class="decision">
              <p v-if="!viewer">尚未选择知情人。选人后再核对原文。</p>
              <p v-else-if="revoking">从「{{scope}}」撤销对 {{label(viewer)}} 的告知「{{prior?.excerpt}}」。</p>
              <p v-else-if="validExcerpt && !selfPrivate">{{scope}} · {{prior?'改为告知':'告知'}} {{label(viewer)}}「{{excerpt}}」</p>
              <label class="line"><input type="checkbox" data-ack v-model="confirmed" :disabled="!ready"/>
                {{revoking?'我确认撤销这条告知':'我已核对人物、分支和原文'}}</label>
              <p v-if="error" role="alert">{{error}}</p>
            </div>
            <div class="line spread">
              <button v-if="prior" data-revoke @click="revoking=!revoking">{{revoking?'取消撤销':'撤销披露'}}</button>
              <button class="primary" data-tell :disabled="!confirmed || !ready" @click="disclose"><Check/>
                {{saving?'正在保存…':revoking?'确认撤销':'确认知情范围'}}</button>
            </div>
          </div>
          <div v-else>
            <p>当前固定版没有对应的设定。可核对已有内容并重新选择。</p>
            <button class="outline" @click="editor?.close();emit('resolve')">{{hasUpdate?'对比世界新版':'前往编辑世界版本'}}</button>
          </div>
        </div>
        <div v-else>
          <p>请在世界版本里添加「本人秘密」或「隐藏设定」，再对比并应用到此分支身份。</p>
          <button class="outline" @click="editor?.close();emit('resolve')">{{hasUpdate?'对比世界新版':'前往编辑世界版本'}}</button>
        </div>
      </fieldset>
    </dialog>
    <dialog ref="preview" class="knowledge" @close="clear" aria-label="知情预览">
      <div class="line spread"><h2>知情预览</h2><button data-close-preview @click="preview?.close()">返回作者管理</button></div>
      <small>{{actor?.label}} · {{scope}}</small>
      <p>选一位查看该人物所知，选多位只看共同可知的内容。所有筛选都在本机完成。</p>
      <div class="line"><label class="line" v-for="m in members" :key="m.id">
        <input type="checkbox" data-participant :value="m.id" v-model="selected" :disabled="m.archived && m.id!==subject"/>{{m.label}}{{m.archived?'（归档）':''}}</label></div>
      <div class="line controls">
        <select v-model="target" aria-label="服务权限筛选">
          <option value="">仅核对知情范围</option>
          <option v-for="r in receivers" :key="r.id" :value="r.id">同时核对 · {{r.name}} · {{r.id.slice(0,6)}}</option>
        </select>
        <label class="line"><input type="checkbox" data-audit v-model="audit"/>作者核对排除原因</label>
        <button class="primary" data-filter :disabled="!selected.length || loading" @click="show">查看{{selected.length>1?'共同':''}}可知资料</button>
      </div>
      <p v-if="error" role="alert">{{error}}</p>
      <section data-readable aria-live="polite">
        <p v-if="loading">正在筛选…</p>
        <p v-else-if="error">未能完成核对，请重试。</p>
        <p v-else-if="!checked">{{selected.length?'已选 '+selected.length+' 人，尚未核对。':'请选择至少一位人物。'}}</p>
        <p v-else-if="!visible.length">已核对，当前选择下没有可展示内容。</p>
        <div v-for="(f,n) in visible" :key="n"><small>{{groups[f.section]}}</small><p>{{f.text}}</p></div>
      </section>
      <section v-if="audit && checked" data-reasons><h3>仅作者核对</h3>
        <div v-for="r in excluded" :key="r.fragmentId"><small>{{r.reason}}</small>
          <p>{{fragments.find(f=>f.id===r.fragmentId)?.text}}</p></div>
      </section>
    </dialog>
  </div>
</template>
<style scoped src="./people.css"></style>
<style scoped>
.access {display:contents}
.knowledge {width:min(740px,94vw);min-height:50vh;overflow-wrap:anywhere}
.knowledge::backdrop {background:#0f111b}
.privacy {width:min(1240px,94vw);max-height:92dvh;overflow-wrap:anywhere;padding:clamp(16px,2.5vw,36px);background:var(--canvas)}
.privacy::backdrop {background:var(--canvas)}
.privacy .subhead {border-bottom:1px solid var(--line);padding:0 0 20px;gap:16px}
.subhead h2 {font-size:24px;margin:0 0 6px}
.author {color:var(--warn)}
.layout {display:grid;grid-template-columns:minmax(0,34%) minmax(0,1fr);gap:clamp(22px,3vw,48px);padding-top:6px}
.secret-list,.grant {display:grid;grid-template-columns:minmax(0,1fr);gap:12px;align-content:start}
.secret-list button {display:block;text-align:left;padding:14px 16px;border:1px solid var(--edge);background:var(--base);border-radius:10px;overflow-wrap:anywhere}
.secret-list button[aria-pressed=true] {border-color:var(--accent);background:var(--selected)}
.secret-list button svg:nth-of-type(2) {margin-left:auto}
.secret-text {display:block;margin:10px 0;line-height:1.8;font-size:15px;color:var(--ink);white-space:pre-wrap}
.secret-list>small {line-height:1.8}
.grant {gap:20px}
.grant label:not(.line) {font-weight:600;font-size:16px}
.grant textarea {font-size:16px;line-height:1.8;width:100%}
.grant small {font-weight:400}
.recipients {display:grid;grid-template-columns:repeat(auto-fit,minmax(min(100%,230px),1fr));gap:10px;margin-top:10px}
.recipients .person {cursor:pointer;display:flex;flex-direction:row;align-items:center;gap:12px;padding:10px 14px;background:var(--base);border:1px solid var(--control);border-radius:10px;font-size:15px}
.person:has(input:checked) {background:var(--selected);border-color:var(--accent)}
.person small {display:block;margin-top:4px}
.person input {margin-left:auto;flex:none;accent-color:var(--accent);width:16px;height:16px}
.face {width:40px;height:40px;border-radius:50%;object-fit:cover;object-position:50% 28%;flex:none;display:grid;place-items:center;background:var(--selected);color:var(--accent);font-size:19px}
.big {width:60px;height:60px}
.existing {color:var(--secondary);margin-top:8px;line-height:1.7;white-space:pre-wrap}
.decision {background:var(--raised);padding:14px 16px;border-radius:10px}
.decision label {cursor:pointer;margin-top:12px;font-size:14px}
.decision p {font-size:14px}
.grant .primary {margin-left:auto}
.controls {margin:20px 0}
section {border-top:1px solid var(--line);padding:18px 0}
section small {color:var(--accent)}
section p {margin:5px 0 14px}
@media(max-height:790px){
  .privacy {padding-block:16px}
  .privacy fieldset {gap:10px}
  .privacy .subhead {padding-bottom:14px}
  .layout {padding-top:0}
  .grant {gap:14px}
  .grant textarea {min-height:80px}
  .secret-list button {padding:12px 16px}
}
@media(max-width:880px){
  .layout {grid-template-columns:minmax(0,1fr);gap:12px}
  .secret-list {grid-template-columns:repeat(auto-fit,minmax(min(220px,100%),1fr))}
  .secret-list>h3,.secret-list>small {grid-column:1/-1}
  .secret-list button {padding:10px 12px}
  .secret-text {margin:4px 0}
  .grant {gap:12px}
}
</style>
