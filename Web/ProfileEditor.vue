<script setup lang="ts">
import { computed, nextTick, ref, watch } from 'vue'
import { ChevronDown, Plus, LockKeyhole } from '@lucide/vue'
import { blank, groups, levels, visibility, type Archive, type Receiver, type Fragment, type Section } from './profiles'
const props=defineProps<{archive:Archive;source:Fragment[];copy:boolean;receivers:Receiver[];confirmTarget?:HTMLElement|null}>()
const emit=defineEmits<{corrected:[]}>()
const root=ref<HTMLElement>(), knowledgeBox=ref<HTMLInputElement>(), serviceBox=ref<HTMLInputElement>()
const expanded=ref(new Set<Fragment>())
const checking=ref(false)
function reveal(section:Section,index=0) {
  const group=root.value?.querySelector<HTMLDetailsElement>('[data-section="'+section+'"]')
  if(!group)return
  group.open=true
  const input=group.querySelectorAll('textarea')[index]
  input?.focus({preventScroll:true})
  group.scrollIntoView({block:'start'})
  input?.scrollIntoView({block:'nearest'})
}
const fields=(section:Section)=>props.archive.fragments.filter(f=>f.section===section)
const examples={basic:'一句灵感，或写下身份、年龄、职业、所属势力…',appearance:'体貌、服饰、动作…',personality:'性格、习惯、面对冲突的反应…',
  history:'过去的经历与动机…',belief:'信念、价值观与认知边界…',speech:'语气、口头禅与交流习惯…',life:'作息、偏好与日常活动…'}
function add(section:Section,kind:Fragment['visibility']='unclassified'){
  props.archive.fragments.push({...blank(section),visibility:kind})
  void nextTick(()=>reveal(section,fields(section).length-1))
}
function remove(item:Fragment) {
  const list=props.archive.fragments
  expanded.value.delete(item)
  list.splice(list.indexOf(item),1)
}
function receiver(item:Fragment,id:string) {
  item.providerId=id||null
  item.providerRevision=props.receivers.find(p=>p.id===id)?.revision??null
}
function changed(item:Fragment,service=false) {
  const old=props.source.find(x=>x.id===item.id)
  return props.copy || !old || old.text!==item.text || old.visibility!==item.visibility ||
    service && (old.providerId!==item.providerId || old.providerRevision!==item.providerRevision)
}
const knowledge=computed(()=>props.archive.fragments.some(f=>f.text && ['public','private'].includes(f.visibility) && changed(f)))
const external=computed(()=>props.archive.fragments.some(f=>f.providerId && changed(f,true)))
const missing=computed(()=>knowledge.value && !props.archive.confirmKnowledge?'知情范围':
  external.value && !props.archive.confirmService?'接收服务授权':'')
function verify() {
  if(!missing.value)return ''
  checking.value=true
  void nextTick(()=>{
    const input=missing.value==='知情范围'?knowledgeBox.value:serviceBox.value
    input?.focus({preventScroll:true})
    input?.scrollIntoView({block:'nearest'})
  })
  return '请先核对并确认'+missing.value+'。'
}
defineExpose({verify})
// 输入和提交可发生在同一轮事件中。仅消除刚才阻止提交的那项，避免把新错误当成已修正。
watch(missing,(_,previous)=>{
  if(checking.value && previous) {checking.value=false;emit('corrected')}
},{flush:'sync'})
watch(()=>props.archive.fragments,(next,prior)=>{
  if(next!==prior){expanded.value.clear();return}
  props.archive.confirmKnowledge=props.archive.confirmService=false
},{deep:true,flush:'sync'})
const audience={public:'同分支、同环境公开',private:'本人秘密 · 本人知道',author:'仅作者设定 · 本人默认不知道',
  mixed:'混合资料 · 仅作者可见',unclassified:'未分类 · 仅作者可见'}
const service=(f:Fragment)=>f.providerId?props.receivers.find(r=>r.id===f.providerId && r.revision===f.providerRevision)?.name:'仅本机'
</script>
<template>
  <div ref="root" class="editor">
    <div class="line levels"><span>详细程度</span>
      <button type="button" v-for="(title,key) in levels" :key="key" :data-level="key"
        :aria-pressed="archive.level===key" @click="archive.level=key">{{title}}</button>
    </div>
    <small>四档只影响生成深度，降档保留已有资料。</small>
    <div class="line directory" aria-label="档案目录">
      <button type="button" v-for="(label,key) in groups" :key="key" @click="reveal(key)">
        {{label}}<small>{{fields(key).filter(f=>f.text.trim()).length||'空'}}</small>
      </button>
    </div>
    <details v-for="(label,key) in groups" :key="key" :open="key==='basic'" :data-section="key">
      <summary>{{label}} <small>{{fields(key).some(f=>f.text.trim())?'已填写':'选填'}}</small></summary>
      <div class="fragment" v-for="(f,index) in fields(key)" :key="f.id??index">
        <textarea :data-text="key==='basic' && !index?'':undefined" :aria-label="label+'片段 '+(index+1)"
          maxlength="50000" v-model="f.text" :placeholder="examples[key]" rows="3"/>
        <div class="line">
          <button type="button" class="policy" :aria-expanded="expanded.has(f)"
            @click="expanded.has(f)?expanded.delete(f):expanded.add(f)">
            <LockKeyhole/><span>{{audience[f.visibility]}}<small>接收服务 · {{service(f)??'原授权已失效'}}</small></span>
            <ChevronDown/>
          </button>
          <button v-if="index" type="button" @click="remove(f)">移除片段</button>
        </div>
        <div v-show="expanded.has(f)" class="permissions">
          <label>人物知情
          <select aria-label="知情范围" v-model="f.visibility" @change="receiver(f,'')">
            <option v-for="(name,v) in visibility" :key="v" :value="v">{{ name }}</option>
          </select>
          </label>
          <label>接收服务
          <select aria-label="允许的接收服务" :disabled="['mixed','unclassified'].includes(f.visibility)"
            :value="f.providerId??''" @change="receiver(f,($event.target as HTMLSelectElement).value)">
            <option value="">仅本地</option>
            <option v-for="r in receivers" :key="r.id" :value="r.id">仅允许 · {{r.name}} · {{r.id.slice(0,6)}}</option>
          </select>
          </label>
          <small>更改知情范围会清除本片段的服务授权。加入分支后可另行告知。</small>
        </div>
        <small v-if="f.providerId && !service(f)" class="invalid">原授权已失效，请展开权限，先改为仅本地。</small>
      </div>
      <div class="line add">
        <button type="button" @click="add(key)"><Plus/>添加片段</button>
        <button v-if="key==='basic'" type="button" @click="add(key,'public')">公开简介</button>
        <button type="button" data-secret @click="add(key,'private')">本人秘密</button>
        <button type="button" data-add-author @click="add(key,'author')">隐藏设定</button>
      </div>
    </details>
    <small>服务授权只限定可接收的供应商和配置版本。外发前仍需逐次预览确认。{{receivers.length?'':'尚未配置供应商，仅本地可用。'}}</small>
    <Teleport :to="confirmTarget??'body'" :disabled="!confirmTarget">
      <div class="approval" v-if="knowledge || external">
        <label class="line" v-if="knowledge"><input ref="knowledgeBox" type="checkbox" data-confirm-knowledge
          v-model="archive.confirmKnowledge"/>已核对公开和本人知情范围</label>
        <label class="line" v-if="external"><input ref="serviceBox" type="checkbox" data-confirm-service
          v-model="archive.confirmService"/>允许所选服务在获准任务中接收对应片段</label>
      </div>
    </Teleport>
  </div>
</template>
<style scoped src="./people.css"></style>
<style scoped>
.editor {display:grid;gap:12px;grid-template-columns:minmax(0,1fr);container-type:inline-size}
.levels span {margin-right:10px}
.levels button {padding:7px 14px;border:1px solid var(--edge)}
.levels button[aria-pressed=true] {border-color:var(--accent);background:var(--selected)}
.directory {gap:2px;border-block:1px solid var(--line);padding:6px 0}
.directory button,.add button {font-size:13px;padding:7px;gap:5px}
.directory small {color:var(--muted)}
details {border-bottom:1px solid var(--line);padding:0 0 8px;scroll-margin:8px}
summary {cursor:pointer;padding:7px 0;font-size:16px;font-weight:600}
summary small {margin-left:8px;font-weight:400}
.fragment {display:grid;gap:6px;padding:8px 0;grid-template-columns:minmax(0,1fr)}
.fragment textarea {line-height:1.85;font-size:17px;font-weight:400;width:100%;field-sizing:content;min-height:112px;resize:none;scroll-margin:10px}
@supports not (field-sizing:content) {.fragment textarea {resize:vertical}}
.fragment select {width:100%}
.policy {font-size:13px;text-align:left;padding:5px 8px}
.policy small {display:block;color:var(--secondary);margin-top:3px}
.policy svg {width:15px}
.policy[aria-expanded=true] svg:last-child {transform:rotate(180deg)}
.permissions {display:grid;grid-template-columns:repeat(auto-fit,minmax(min(190px,100%),1fr));gap:10px;background:var(--raised);padding:12px;border-radius:10px}
.permissions small {grid-column:1/-1}
.invalid {color:var(--warn)}
.approval {display:flex;flex-wrap:wrap;gap:6px 16px;font-size:13px;line-height:1.5}
.approval label {display:flex;flex-direction:row;flex-wrap:nowrap;align-items:center;cursor:pointer;color:var(--body)}
.approval input {flex:none}
.add {gap:0}
</style>
