<script setup lang="ts">
import {ref,watch} from 'vue'
import {X,UserRound,UsersRound,MessagesSquare} from '@lucide/vue'
import {api,connected} from './service'
import type {GroupDetail,GroupPerson,Room} from './chat'

const props=defineProps<{room:Room;detail:GroupDetail;rooms:Room[]}>()
const emit=defineEmits<{close:[];private:[id:string]}>()
const dialog=ref<HTMLDialogElement>()
const person=ref<GroupPerson>(),visible=ref<{text:string}[]>([]),hint=ref('')
const label=ref(''),busy=ref(false)
let ticket=0
async function begin(){
  if(!person.value || props.room.archived || busy.value || !label.value.trim() || !connected.value)return
  const seq=ticket
  busy.value=true
  try{
    const result=await api('groups/private',{operationId:crypto.randomUUID(),conversationId:props.room.id,
      instanceId:person.value.id,stamp:props.detail.stamp,label:label.value})
    if(seq===ticket){emit('private',result.id);close()}
  }catch(e){if(seq===ticket)hint.value=(e as Error).message}
  finally{busy.value=false}
}
function close(){
  ticket++
  person.value=undefined
  visible.value=[]
  dialog.value?.close()
}
watch([()=>props.detail.stamp,connected],close)
async function inspect(m:GroupPerson){
  const seq=++ticket
  person.value=m
  label.value=m.period && m.period!==m.label?m.label+' · '+m.period:m.label
  visible.value=[]
  dialog.value?.showModal()
  hint.value=''
  if(m.mine)return
  hint.value='正在核对可见资料…'
  try{
    const data=await api('groups/'+props.room.id+'/member/'+m.id)
    if(seq!==ticket)return
    visible.value=data
    hint.value=data.length?'':'暂无对你可见的档案片段。'
  }catch{if(seq===ticket)hint.value='暂时无法核对资料，请关闭后重试。'}
}
</script>
<template>
  <aside class="chat-art group-space">
    <div class="row"><strong>群空间</strong><button aria-label="收起群空间" @click="$emit('close')"><X/></button></div>
    <div class="group-cover"><img v-if="room.avatar" alt="" :src="'/api/images/'+room.avatar"><UsersRound v-else/><h2>{{room.label}}</h2></div>
    <section>
      <h3>群成员 · {{detail.members.length}}</h3>
      <div class="group-members">
        <button v-for="m in detail.members" :key="m.id" data-member :disabled="!connected" @click="inspect(m)" :title="[m.label,m.period,m.medium,m.id.slice(0,6)].filter(Boolean).join(' · ')">
          <span class="face"><img v-if="m.avatar" alt="" :src="'/api/images/'+m.avatar+'?small=true'"><UserRound v-else-if="m.mine"/><b v-else>{{Array.from(m.label)[0]}}</b></span>
          <span>{{m.label}}{{m.mine && m.label!=='我'?' · 我':''}}</span>
          <small v-if="!m.mine && m.period && m.period!==m.label">{{m.period}}</small>
          <small v-else-if="detail.members.some(x=>x.id!==m.id && x.label===m.label)">{{m.id.slice(0,6)}}</small>
        </button>
      </div>
    </section>
    <section v-if="detail.limits" class="cross-life">
      <h3>生活环境</h3>
      <p v-for="m in detail.members" :key="m.id">{{m.label}}{{!m.mine && m.period!==m.label?' · '+m.period:''}} · {{m.medium}}<br><small>{{m.residence}}</small></p>
      <small>{{detail.limits}}</small>
    </section>
    <section><h3>群聊演员</h3><p>{{detail.model}}</p>
      <p v-for="text in detail.routes.excluded" :key="text">{{text}}</p>
      <small>发言后手动邀请，不会自动回复。</small></section>
    <section><h3>群缘起</h3><p>{{detail.origin}}</p><template v-if="detail.rules"><h3>交流限制</h3><p>{{detail.rules}}</p></template></section>
    <dialog class="chat-sheet member-card" ref="dialog" @cancel.prevent="close">
      <template v-if="person">
        <header><h2>{{person.label}}</h2><button aria-label="关闭成员资料" @click="close"><X/></button></header>
        <div class="sheet-body">
          <img v-if="person.avatar" alt="" :src="'/api/images/'+person.avatar">
          <p>{{room.world}} · {{room.branch}} · {{person.id.slice(0,6)}}</p>
          <p v-if="person.residence">{{person.period}} · {{person.residence}}<br>{{person.understanding}}</p>
          <p>通讯媒介 · {{person.medium}} · 从第 {{person.joined}} 条起可见</p>
          <small v-if="hint">{{hint}}</small><p v-for="(f,i) in visible" :key="i">{{f.text}}</p>
        </div>
        <footer v-if="!person.mine && !person.privateId && !room.archived">
          <label>私聊中可见的称呼 <input data-private-label maxlength="80" v-model="label"></label>
          <button data-start-private class="primary" :disabled="busy || !label.trim() || label.length>80" @click="begin">与此人开始私聊</button>
          <small>沿用本分支身份，不带入群消息或头像。</small>
        </footer>
        <footer v-else-if="person.privateId"><button class="primary" data-member-private @click="$emit('private',person.privateId);close()"><MessagesSquare/>
          {{rooms.find(r=>r.id===person?.privateId)?.archived?'查看已归档或暂停的私聊':'进入已有私聊'}}</button></footer>
      </template>
    </dialog>
  </aside>
</template>
