<script setup lang="ts">
import {computed,ref} from 'vue'
import {UserPlus,X} from '@lucide/vue'
import {api,connected} from './service'
import {demoTarget,sameTarget,type GroupTarget,type GroupRoutes} from './chat'

type Candidate={residence?:string;source:string;kind:'existing'|'place'|'prototype';name:string;edition:number;avatar:string|null}
type Member={intro?:{period:string;understanding:string;stay:string;attitude:string};source:string;label:string;medium:string;motive:string;showArt:boolean;solo:boolean}
type Form={operationId:string;conversationId:string;stamp:string;label:string;origin:string;rules:string;cover:string|null;model:string;defaultTarget:GroupTarget|null;members:Member[]}
type Options={form:Form;plan:{world:string;branch:string;environment:string;me:Candidate;candidates:Candidate[];cover:string|null};next:number;effective:string;routes:GroupRoutes}

const props=defineProps<{id:string}>()
const emit=defineEmits<{refresh:[]}>()
const dialog=ref<HTMLDialogElement>(),data=ref<Options>(),form=ref<Form>(),error=ref(''),busy=ref(false)
const receipt=ref<Form>(),review=ref(false)
const revoking=ref(false)
const plan=computed(()=>data.value?.plan)
const models=computed(()=>data.value?.routes.models.filter(m=>!sameTarget(m.target,demoTarget))??[])
const target=computed(()=>models.value.find(m=>sameTarget(m.target,form.value?.defaultTarget)))
const removed=computed(()=>data.value?.form.members.filter(m=>!has(m.source))??[])
const added=computed(()=>form.value?.members.filter(m=>!old(m.source))??[])
const eligible=computed(()=>plan.value?.candidates.filter(c=>!has(c.source))??[])
const valid=computed(()=>form.value && form.value.members.length>=3 && form.value.label.trim() && form.value.origin.trim() &&
  (form.value.model!=='online' || !!target.value) &&
  form.value.members.every(m=>m.label.trim() && m.medium.trim() && m.motive.trim() && (!m.intro || Object.values(m.intro).every(v=>v.trim()))))
function old(id:string){return data.value?.form.members.find(m=>m.source===id)}
function has(id:string){return form.value?.members.some(m=>m.source===id)}
function source(id:string){return plan.value?.me.source===id?plan.value.me:plan.value?.candidates.find(c=>c.source===id)}
function explain(id:string){
  const c=source(id)
  return old(id)?'已在群中':c?.kind==='existing'?'沿用实例':c?.kind==='place'?'新建实例':'新建世界版本和实例'
}
async function open(){
  if(dialog.value?.open)return
  dialog.value?.showModal()
  if(receipt.value)return
  error.value=''
  review.value=false
  revoking.value=false
  form.value=data.value=undefined
  busy.value=true
  try{
    const result:Options=await api('groups/'+props.id+'/settings')
    if(result.form.conversationId!==props.id)throw new Error('请重新打开群设置。')
    data.value=result
    form.value=structuredClone(result.form)
    form.value.defaultTarget??=null
  }catch(e){error.value=(e as Error).message}
  finally{busy.value=false}
}
defineExpose({open})
function add(c:Candidate){
  if(!form.value || has(c.source))return
  form.value.members.push(old(c.source)?{...old(c.source)!}:{source:c.source,label:c.name,medium:'文字',motive:'',solo:false,showArt:false,
    intro:form.value.members[0]?.intro?{period:c.name,understanding:'只收发文字',stay:'了解彼此的见闻',attitude:'先试探来意'}:undefined})
}
function dismiss(){
  receipt.value=form.value=data.value=undefined
  dialog.value?.close()
}
function close(){if(!busy.value)dismiss()}
async function revoke(){
  if(busy.value || !revoking.value || !connected.value)return
  busy.value=true
  error.value=''
  try{
    await api('groups/'+props.id+'/revoke',{})
    dismiss()
    emit('refresh')
  }catch(e){error.value='撤销结果未确认。'+(e as Error).message}
  finally{busy.value=false}
}
async function save(checking=false){
  if(!form.value || !valid.value || busy.value || !connected.value)return
  const cmd=receipt.value??{...form.value,defaultTarget:form.value.model==='online'?form.value.defaultTarget:null,operationId:crypto.randomUUID()}
  busy.value=true
  error.value=''
  try{
    const result=await api('groups/'+(checking?'change-status':'change'),cmd)
    if(result.state!=='committed' || result.id!==cmd.operationId)throw new Error()
    dismiss()
    emit('refresh')
  }catch(e){
    if((e as {status?:number}).status===400){
      receipt.value=undefined
      error.value=(e as Error).message+' 如有其他修改，请关闭后重新打开。'
    }else{
      receipt.value=cmd
      error.value='尚未确认群设置，请先核对保存结果。'
    }
  }finally{busy.value=false}
}
</script>

<template>
  <dialog class="chat-sheet new-group group-settings" ref="dialog" @cancel.prevent="close" aria-label="群设置">
    <header><h2>{{revoking?'撤销历史授权':review?'核对群设置':'群设置'}}</h2><button aria-label="关闭群设置" @click="close"><X/></button></header>
    <div class="sheet-body" v-if="form && plan && data">
      <small>{{plan.world}} · {{plan.branch}} · {{plan.environment}}</small>
      <template v-if="revoking">
        <p>将停止在「{{data.form.label}}」中继续外发此前的在线历史。旧批准和未送达的回复会失效。</p>
        <p>已经送达的记录、已发生的费用和人物档案的服务授权保留。此次操作不保存正在编辑的群设置。</p>
      </template>
      <template v-else-if="!review">
        <label>群名<input v-model="form.label" data-edit-group maxlength="80"></label>
        <div class="group-grid">
          <label>群缘起<textarea v-model="form.origin" maxlength="2000" rows="2"/></label>
          <label>交流限制<textarea v-model="form.rules" maxlength="1000" rows="2"/></label>
        </div>
        <div class="group-grid">
          <label>群封面<select v-model="form.cover">
            <option :value="null">默认封面</option>
            <option v-if="plan.cover" :value="plan.cover">当前世界封面</option>
            <option v-if="data.form.cover && data.form.cover!==plan.cover" :value="data.form.cover">保留原封面</option>
          </select></label>
          <label>默认模型<select data-group-model v-model="form.model">
            <option value="inherit">继承世界、演员或全局设置</option>
            <option value="demo">指定本地模拟</option><option value="online">指定在线模型</option><option value="off">关闭回应</option>
          </select></label>
        </div>
        <label v-if="form.model==='online'">会话默认接收方
          <select data-group-default-target v-model="form.defaultTarget">
            <option :value="null">选择服务与模型</option>
            <option v-if="form.defaultTarget && !target" :value="form.defaultTarget" disabled>{{form.defaultTarget.model}} · 当前不可用</option>
            <option v-for="m in models" :key="m.target.provider+m.target.model" :value="m.target">{{m.service}} · {{m.target.model}}</option>
          </select>
          <small v-if="!target">请选择有效目标。可在「设置 → 模型供应商」中管理服务。</small>
        </label>
        <div class="group-routing" data-group-effective>
          <p>当前生效 · {{data.effective}}</p>
          <p v-for="text in data.routes.excluded" :key="text">{{text}}</p>
          <small>只在你邀请并批准后请求。每次外发须单独确认，默认不带历史。</small>
          <button data-group-revoke :disabled="busy || !connected" @click="revoking=true">撤销历史授权</button>
        </div>
        <h3>成员 · {{form.members.length}}</h3>
        <small>至少保留我和两位人物。称呼和头像只影响往后发出的消息。</small>
        <section class="pick" v-for="(m,i) in form.members" :key="m.source" data-edit-member>
          <div class="row">
            <b>{{source(m.source)?.name??m.label}}</b>
            <small v-if="source(m.source)?.residence">{{source(m.source)?.residence}}</small>
            <small>{{explain(m.source)}} · {{m.source.slice(0,6)}}</small>
            <button v-if="m.source!==plan.me.source" data-remove-member class="remove-member"
              :disabled="form.members.length<=3" @click="form.members.splice(i,1)">移出</button>
          </div>
          <div class="group-grid">
            <label>群内称呼<input data-edit-label v-model="m.label" maxlength="80"></label>
            <label>媒介<input v-model="m.medium" maxlength="80"></label>
          </div>
          <label>加入动机 · 仅作者可见<input v-model="m.motive" maxlength="1000" data-edit-motive></label>
          <div class="group-grid" v-if="m.intro">
            <label>公开时期或别名<input v-model="m.intro.period" maxlength="80"></label>
            <label>公开媒介理解<input v-model="m.intro.understanding" maxlength="200"></label>
            <label>留下理由 · 仅作者<input v-model="m.intro.stay" maxlength="500"></label>
            <label>陌生态度 · 仅作者<input v-model="m.intro.attitude" maxlength="500"></label>
          </div>
          <div class="row group-toggles">
            <label v-if="source(m.source)?.avatar || old(m.source)?.showArt">
              <input type="checkbox" v-model="m.showArt">使用头像
              <img v-if="source(m.source)?.avatar" alt="" :src="'/api/images/'+source(m.source)?.avatar+'?small=true'">
            </label>
            <label v-if="m.source!==plan.me.source"><input type="checkbox" v-model="m.solo">只旁听，需独立判断</label>
          </div>
        </section>
        <h3>邀请同分支人物</h3>
        <small>加入或复入都从确认后的下一条消息开始，不共享旧记录。</small>
        <button v-for="c in eligible" :key="c.source" class="invite" data-add-member @click="add(c)">
          <UserPlus/>{{c.name}} {{c.residence}} · {{c.source.slice(0,6)}} · 第 {{c.edition}} 版 · {{explain(c.source)}}
        </button>
        <p v-if="!eligible.length">暂时没有其他可选人物。可先到角色图鉴创建人物。</p>
      </template>
      <template v-else>
        <h3>{{form.label}}</h3><p>{{form.origin}}</p><p v-if="form.rules">{{form.rules}}</p>
        <p>默认模型 · {{form.model==='demo'?'本地模拟':form.model==='off'?'关闭回应':form.model==='online'?target?.service+' · '+target?.target.model:'沿用上级设置'}}</p>
        <p v-for="m of form.members" :key="m.source">{{m.label}} · {{m.source.slice(0,6)}} · {{m.medium}} · {{m.intro?m.intro.period+" · "+m.intro.understanding+" · ":""}}{{explain(m.source)}}{{m.solo?' · 只旁听':''}}</p>
        <p v-if="added.length" class="group-impact">新加入的 {{added.map(m=>m.label).join('、')}} 从第 {{data.next}} 条起可见，不补看之前的对话。</p>
        <p v-if="removed.length" class="group-impact">将移出 {{removed.map(m=>m.label).join('、')}}。不再接收新消息，历史、人物和其他会话保留。复入不会自动恢复旧权限。</p>
        <p>保存后会停止本群尚未送达的旧回应，旧预览与待采纳候选失效。已送达的消息和已发生的费用保留。</p>
      </template>
    </div>
    <p v-if="error" role="alert" class="group-error">{{error}}</p>
    <footer>
      <button @click="close">取消</button>
      <button v-if="(review || revoking) && !receipt" :disabled="busy" @click="review=revoking=false">上一步</button>
      <button v-if="revoking" data-confirm-group-revoke class="primary" :disabled="busy || !connected" @click="revoke">确认撤销</button>
      <button v-else-if="!review" data-review-edit class="primary" :disabled="!valid || busy" @click="review=true">核对变更</button>
      <button v-else data-save-group class="primary" :disabled="!connected || busy" @click="save(!!receipt)">{{receipt?'核对保存结果':'确认保存'}}</button>
    </footer>
  </dialog>
</template>
