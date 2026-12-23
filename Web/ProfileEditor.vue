<script setup lang="ts">
import { computed, watch } from 'vue'
import { Plus, LockKeyhole } from '@lucide/vue'
import { blank, groups, levels, visibility, type Archive, type Receiver, type Fragment, type Section } from './profiles'
const props=defineProps<{archive:Archive;source:Fragment[];copy:boolean;receivers:Receiver[]}>()
const fields=(section:Section)=>props.archive.fragments.filter(f=>f.section===section)
const examples={basic:'一句灵感，或写下身份、年龄、职业、所属势力…',appearance:'体貌、服饰、动作…',personality:'性格、习惯、面对冲突的反应…',
  history:'过去的经历与动机…',belief:'信念、价值观与认知边界…',speech:'语气、口头禅与交流习惯…',life:'作息、偏好与日常活动…'}
function add(section:Section,kind:Fragment['visibility']='unclassified'){
  props.archive.fragments.push({...blank(section),visibility:kind})
}
function remove(item:Fragment) {
  const list=props.archive.fragments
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
watch(()=>props.archive.fragments,()=>{
  props.archive.confirmKnowledge=props.archive.confirmService=false
},{deep:true,flush:'sync'})
</script>
<template>
  <div class="editor">
    <div class="line levels"><span>详细程度</span>
      <button type="button" v-for="(title,key) in levels" :key="key" :data-level="key"
        :aria-pressed="archive.level===key" @click="archive.level=key">{{title}}</button>
    </div>
    <small>四档共用资料，降档保留内容。AI 补全尚未开放。</small>
    <details v-for="(label,key) in groups" :key="key" :open="key==='basic'" :data-section="key">
      <summary>{{label}}</summary>
      <div class="fragment" v-for="(f,index) in fields(key)" :key="f.id??index">
        <textarea :data-text="key==='basic' && !index?'':undefined" :aria-label="label+'片段 '+(index+1)"
          maxlength="50000" v-model="f.text" :placeholder="examples[key]" rows="3"/>
        <div class="line">
          <LockKeyhole :size="15"/>
          <select aria-label="知情范围" v-model="f.visibility" @change="receiver(f,'')">
            <option v-for="(name,v) in visibility" :key="v" :value="v">{{ name }}</option>
          </select>
          <select aria-label="允许的接收服务" :disabled="['mixed','unclassified'].includes(f.visibility)"
            :value="f.providerId??''" @change="receiver(f,($event.target as HTMLSelectElement).value)">
            <option value="">仅本地</option>
            <option v-for="r in receivers" :key="r.id" :value="r.id">仅允许 · {{r.name}} · {{r.id.slice(0,6)}}</option>
          </select>
          <button v-if="index" type="button" @click="remove(f)">移除片段</button>
        </div>
        <small v-if="f.providerId && !receivers.some(r=>r.id===f.providerId && r.revision===f.providerRevision)">原授权已失效，请先改为仅本地。</small>
        <small v-else-if="f.visibility==='private'">本人知道。加入分支后可另指定知情人。</small>
        <small v-else-if="f.visibility==='author'">本人也不知道。加入分支后可明确披露。</small>
        <small v-else-if="f.visibility==='public'">仅限同一分支和环境。外发还需独立授权。</small>
        <small v-else>仅作者可见，不会自动外发。</small>
      </div>
      <div class="line add">
        <button type="button" @click="add(key)"><Plus/>添加片段</button>
        <button v-if="key==='basic'" type="button" @click="add(key,'public')">公开简介</button>
        <button type="button" data-secret @click="add(key,'private')">本人秘密</button>
        <button type="button" @click="add(key,'author')">隐藏设定</button>
      </div>
    </details>
    <small>服务授权只限定可接收的供应商和配置版本。当前不会发送档案。{{receivers.length?'':'尚未配置供应商，仅本地可用。'}}</small>
    <label class="line" v-if="knowledge"><input type="checkbox" data-confirm-knowledge v-model="archive.confirmKnowledge"/>确认上述公开和本人知情范围</label>
    <label class="line" v-if="external"><input type="checkbox" data-confirm-service v-model="archive.confirmService"/>确认允许所选服务在获准任务中接收对应片段</label>
  </div>
</template>
<style scoped src="./people.css"></style>
<style scoped>
.editor {display:grid;gap:11px}
.levels span {margin-right:10px}
.levels button {padding:7px 18px;border:1px solid #3c4055}
.levels button[aria-pressed=true] {background:#644d99;color:#fff}
details {border:1px solid #393e54;border-radius:10px;background:#161924}
details[open] {border-color:#766093}
summary {cursor:pointer;padding:12px 16px;font-size:16px;font-weight:600}
details[open] summary {background:linear-gradient(100deg,#3a3055,#232438);border-radius:10px 10px 0 0}
.fragment {display:grid;gap:8px;padding:12px 14px 5px}
.fragment textarea {line-height:1.75;width:100%;field-sizing:content;max-height:46vh}
.fragment select {padding:6px}
.add {padding:4px 10px 10px;gap:0}
.add button {font-size:13px}
</style>
