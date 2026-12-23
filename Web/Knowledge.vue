<script setup lang="ts">
import { computed, ref, watch, onBeforeUnmount } from 'vue'
import { Eye, UsersRound } from '@lucide/vue'
import { api } from './service'
import { groups,visibility,type Fragment,type Disclosure,type Receiver,type Section } from './profiles'

const props=defineProps<{revision:string;subject:string;branch:string;world:string;fragments:Fragment[];
  grants:Disclosure[];members:{id:string;label:string}[];receivers:Receiver[];readonly?:boolean}>()
const emit=defineEmits<{saved:[]}>()
const selected=ref<string[]>([props.subject]), target=ref(''), audit=ref(false)
const visible=ref<{section:Section;text:string}[]>([]), excluded=ref<{fragmentId:string;reason:string}[]>([])
const preview=ref<HTMLDialogElement>(), editor=ref<HTMLDialogElement>()
const error=ref(''), saving=ref(false), loading=ref(false), confirmed=ref(false)
const fragment=ref(''), viewer=ref(''), excerpt=ref(''), op=ref('')
const eligible=computed(()=>props.fragments.filter(f=>f.text && ['private','author'].includes(f.visibility)))
const active=computed(()=>eligible.value.find(f=>f.id===fragment.value))
const prior=computed(()=>props.grants.find(g=>g.fragmentId===fragment.value && g.viewerId===viewer.value))
const label=(id:string)=>props.members.find(m=>m.id===id)?.label
let serial=0
function clear() {
  serial++
  visible.value=[]
  excluded.value=[]
  loading.value=false
  error.value=''
}
onBeforeUnmount(clear)
watch([selected,target,audit],clear,{deep:true,flush:'sync'})
watch([viewer,fragment],()=>{
  confirmed.value=false
  excerpt.value=prior.value?.excerpt??active.value?.text??''
  error.value=''
  op.value=crypto.randomUUID()
})
watch(excerpt,()=>{confirmed.value=false;op.value=crypto.randomUUID()})
function start() {
  fragment.value=eligible.value[0]?.id??''
  viewer.value=props.members.find(m=>m.id!==props.subject)?.id??props.subject
  confirmed.value=false
  error.value=''
  editor.value?.showModal()
}
async function disclose(revoke=false) {
  if(saving.value || !confirmed.value) return
  saving.value=true
  error.value=''
  try {
    await api('people',{operationId:op.value,action:'disclose',revision:props.revision,branchId:props.branch,id:props.subject,
      otherId:viewer.value,fragmentId:fragment.value,text:revoke?'':excerpt.value,mode:'confirm'})
    editor.value?.close()
    emit('saved')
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
    if(id===serial){visible.value=content;excluded.value=reasons}
  } catch(e){if(id===serial)error.value=(e as Error).message}
  finally {if(id===serial) loading.value=false}
}
</script>
<template>
  <div class="line access">
    <button class="primary" data-preview @click="openPreview"><Eye/>知情预览</button>
    <button v-if="!readonly" data-disclose @click="start"><UsersRound/>指定知情人</button>
    <dialog ref="editor" aria-label="指定知情人" @cancel="saving && $event.preventDefault()">
      <fieldset :disabled="saving">
        <h2>指定知情人</h2>
        <small>只在当前分支生效。披露依据此实例的固定资料版本，不会授权任何在线服务。</small>
        <template v-if="active">
          <label>选择秘密或隐藏设定<select v-model="fragment">
            <option v-for="f in eligible" :key="f.id" :value="f.id">{{groups[f.section]}} · {{visibility[f.visibility]}} · {{f.text.slice(0,30)}}</option>
          </select></label>
          <p>{{active.text}}</p>
          <small v-for="g in grants.filter(g=>g.fragmentId===fragment)" :key="g.viewerId">{{label(g.viewerId)}} 已知「{{g.excerpt}}」</small>
          <label>指定实例<select v-model="viewer" data-viewer><option v-for="m in members" :value="m.id" :key="m.id">{{m.label}}</option></select></label>
          <label>实际披露的连续原文<textarea data-excerpt v-model="excerpt"/></label>
          <label class="line"><input type="checkbox" data-ack v-model="confirmed"/>确认更改这位人物的知情范围</label>
          <strong v-if="error" role="alert">{{error}}</strong>
        </template>
        <p v-else>在世界版本里添加「本人秘密」或「隐藏设定」，应用到此实例后即可指定知情人。</p>
        <div class="line end"><button @click="editor?.close()">关闭</button>
          <button v-if="prior" :disabled="!confirmed" @click="disclose(true)">撤销披露</button>
          <button v-if="active" data-tell class="primary" :disabled="!confirmed || !excerpt.trim()" @click="disclose()">保存披露</button>
        </div>
      </fieldset>
    </dialog>
    <dialog ref="preview" class="knowledge" @close="clear" aria-label="知情预览">
      <div class="line spread"><h2>知情预览</h2><button data-close-preview @click="preview?.close()">返回作者管理</button></div>
      <p>选一位查看该人物所知，选多位只看共同可知的内容。所有筛选都在本机完成。</p>
      <div class="line"><label class="line" v-for="m in members" :key="m.id">
        <input type="checkbox" data-participant :value="m.id" v-model="selected"/>{{m.label}}</label></div>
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
        <p v-else-if="!visible.length">暂无可展示内容</p>
        <div v-for="(f,n) in visible" :key="n"><small>{{groups[f.section]}}</small><p>{{f.text}}</p></div>
      </section>
      <section v-if="audit" data-reasons><h3>仅作者核对</h3>
        <div v-for="r in excluded" :key="r.fragmentId"><small>{{r.reason}}</small>
          <p>{{fragments.find(f=>f.id===r.fragmentId)?.text}}</p></div>
      </section>
    </dialog>
  </div>
</template>
<style scoped src="./people.css"></style>
<style scoped>
.access {margin:12px 0}
.knowledge {width:min(740px,94vw);min-height:50vh}
.knowledge::backdrop {background:#0f111b}
.controls {margin:20px 0}
section {border-top:1px solid #45475d;padding:18px 0}
section small {color:#c9aeff}
section p {margin:5px 0 14px}
</style>
