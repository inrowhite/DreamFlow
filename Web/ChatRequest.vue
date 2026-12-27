<script setup lang="ts">
import {computed,onBeforeUnmount,ref,watch} from 'vue'
import {SlidersHorizontal,X} from '@lucide/vue'
import {api,connected} from './service'
import type {Room,Progress} from './chat'

type Target={provider:string;model:string}
type Grant={relation:string;history:boolean;environment:boolean;fragments:string[]}
type Options={snapshot:string;target?:Target;source:string;service:string;address:string;problem?:string
  models:{target:Target;service:string}[];grant?:Grant;environment:string;available:{key:string;section:string;text:string}[]}
type Preview={id:string;expires:string;address:string;payload:unknown;sequences:number[];versions:number[];omitted:number;materials:string[];excluded:string[]
  quote:{request:{input:number;output:number};estimate:number;price:{accounting:string};needsConfirmation:boolean}}
const props=defineProps<{room:Room;text:string;revision:number;retry?:Progress;locked:boolean}>()
const emit=defineEmits<{settings:[];ready:[id?:string];cancelRetry:[]}>()
const dialog=ref<HTMLDialogElement>(),options=ref<Options>(),preview=ref<Preview>(),error=ref(''),loading=ref(false)
const once=ref<Target>(),model=ref<Target>(),level=ref('本次指定'),stream=ref(true)
const relation=ref(''),environment=ref(false),history=ref(false),fragments=ref<string[]>([])
const choice=computed(()=>({conversationId:props.room.id,once:once.value}))
const dirtyModel=computed(()=>model.value?.provider!==options.value?.target?.provider || model.value?.model!==options.value?.target?.model)
const dirtyGrant=computed(()=>!!options.value?.grant && (relation.value!==options.value.grant.relation ||
  history.value!==options.value.grant.history || environment.value!==options.value.grant.environment ||
  JSON.stringify(fragments.value)!==JSON.stringify(options.value.grant.fragments)))
const modelName=computed(()=>options.value?.target?.model||'选择在线模型')
let ticket=0,timer=0,expiry=0
function invalidate(){
  clearTimeout(timer);clearTimeout(expiry);preview.value=undefined;emit('ready');error.value=''
  return ++ticket
}
async function load(){
  const seq=invalidate()
  options.value=undefined
  if(!connected.value)return
  loading.value=true
  try{
    const view:Options=await api('chat/options',choice.value)
    if(seq!==ticket)return
    options.value=view
    model.value=view.target??undefined
    relation.value=view.grant?.relation??''
    environment.value=view.grant?.environment??false
    history.value=view.grant?.history??false
    fragments.value=[...view.grant?.fragments??[]]
    schedule()
  }catch(e){if(seq===ticket)error.value=(e as Error).message}
  finally{if(seq===ticket)loading.value=false}
}
function schedule(){
  if(!options.value)return
  const seq=invalidate()
  loading.value=false
  if(dirtyModel.value || dirtyGrant.value){error.value='选择尚未应用，请更新或重新核对。';return}
  if(!connected.value || !options.value.grant || options.value.problem || (!props.retry && !props.text.trim()) || props.locked)return
  loading.value=true
  timer=window.setTimeout(async()=>{
    try{
      const data:Preview=await api('chat/preview',{choice:choice.value,text:props.retry?'':props.text,
        revision:props.revision,rewrite:props.retry?.rewrite,retry:props.retry?.rewrite?undefined:props.retry?.id,stream:stream.value})
      if(seq!==ticket)return
      preview.value=data
      emit('ready',data.id)
      expiry=window.setTimeout(()=>{
        if(seq!==ticket)return
        invalidate()
        error.value='预览已过期，请重新核对。'
      },Math.max(0,Date.parse(data.expires)-Date.now()))
    }catch(e){if(seq===ticket)error.value=(e as Error).message}
    finally{if(seq===ticket)loading.value=false}
  },180)
}
async function change(path:string){
  const view=options.value
  if(!view)return
  const seq=invalidate()
  loading.value=true
  try{
    if(path==='model' && level.value==='本次指定')once.value=model.value
    else{
      await api('chat/'+path,path==='revoke'?choice.value:{choice:choice.value,snapshot:view.snapshot,
        level:level.value,target:model.value,fragments:fragments.value,relation:relation.value,environment:environment.value,history:history.value})
      if(seq!==ticket)return
      if(path==='model')once.value=undefined
    }
    await load()
    if(path==='authorize' && options.value?.grant)dialog.value?.close()
  }catch(e){if(seq===ticket)error.value=(e as Error).message}
  finally{if(seq===ticket)loading.value=false}
}
watch([dirtyModel,dirtyGrant],()=>{if(options.value)schedule()})
watch([()=>props.room.last,()=>props.room.history,()=>props.room.edition,()=>props.room.me,connected],load,{immediate:true})
watch(()=>[props.text,props.revision,props.retry?.id,props.locked,stream.value],schedule,{flush:'sync'})
onBeforeUnmount(invalidate)
function sent(){
  once.value=undefined
  void load()
}
defineExpose({load,sent,open:()=>dialog.value?.showModal()})
</script>
<template>
  <div class="request-line">
    <button data-request aria-label="核对在线模型、资料和本轮费用" @click="dialog?.showModal()" :title="options?.address">
      <SlidersHorizontal/><b>{{options?.service}} {{modelName}}</b>
      <span>{{options?.source}} · {{room.me}}</span>
      <strong v-if="preview" data-estimate>{{retry?.rewrite?'重生成 · ':retry?'重试 · ':''}}约 {{preview.quote.request.input}} → ≤ {{preview.quote.request.output}} Token · {{preview.quote.estimate}} {{preview.quote.price.accounting}}</strong>
      <strong v-else>{{error || options?.problem || (loading?'正在核对…':options?.grant?'已授权 · 模拟记录不发送':'核对资料与服务')}}</strong>
    </button>
    <button v-if="retry" @click="emit('cancelRetry')">取消{{retry.rewrite?'重生成':'重试'}}</button>
  </div>
  <dialog ref="dialog" class="request-sheet" aria-label="在线私聊请求">
    <div class="row"><h2>本轮在线请求</h2><button @click="emit('settings')">模型与预算设置</button>
      <button aria-label="关闭预览" data-request-close @click="dialog?.close()"><X/></button></div>
    <p>{{room.me}} 与 {{room.label}} · 固定稿第 {{room.edition}} 版。仅本次输入、双方称呼及核准的资料会发送。模拟记录、草稿副本与试聊均排除。</p>
    <div class="row"><strong v-if="error || options?.problem" role="alert">{{error || options?.problem}}</strong>
      <button data-recheck @click="load" :disabled="loading">重新核对</button></div>
    <template v-if="options">
      <p>{{options.source}} · {{options.service}} {{modelName}}<br>{{options.address}}</p>
      <div class="row">
        <select aria-label="选择模型" data-chat-model v-model="model">
          <option :value="undefined">清除指定，沿用下一级</option>
          <option v-for="m in options.models" :key="m.target.provider+m.target.model" :value="m.target">{{m.service}} · {{m.target.model}}</option>
        </select>
        <select aria-label="生效范围" v-model="level"><option v-for="name in ['本次指定','人物实例','会话默认','世界职责']" :key="name">{{name}}</option></select>
        <button data-use-model @click="change('model')" :disabled="loading">应用</button>
      </div>
      <label><input type="checkbox" v-model="stream">优先流式回复，模型不支持时整条接收</label>
      <template v-if="!options.problem">
        <h3>允许当前服务的演员使用</h3>
        <p>仅勾选可以直接说出的原文。重新授权将隔离旧范围下的历史。</p>
        <label v-for="f in options.available" :key="f.key"><input type="checkbox" v-model="fragments" :value="f.key">{{f.section}} · {{f.text}}</label>
        <p v-if="!options.available.length">暂无共同可知且已授权给该服务的档案片段。可在世界人物档案中设置并应用新版。</p>
        <label>双方认可的关系 <select data-chat-relation v-model="relation"><option value="">不提供</option>
          <option v-for="s in ['初识','相识','熟悉','亲近','戒备']" :key="s">{{s}}</option></select></label>
        <label><input type="checkbox" v-model="environment">{{options.environment}}</label>
        <label><input type="checkbox" v-model="history">允许再次发送同一授权下的近期在线对话，仍受演员历史设置限制</label>
        <div class="row"><button data-chat-allow class="allow" :disabled="loading || dirtyModel || (!!options.grant && !dirtyGrant)" @click="change('authorize')">{{options.grant?(dirtyGrant?'更新授权':'已授权'):'确认接收方与范围'}}</button>
          <button v-if="options.grant" data-chat-revoke @click="change('revoke')">撤销授权</button></div>
      </template>
      <section v-if="preview" data-chat-preview>
        <h3>实际发送内容</h3>
        <p>POST {{preview.address}}</p>
        <p>{{preview.materials.join(' · ')}}</p>
        <p>在线历史序号 {{preview.sequences.map((n,i)=>n+'（第'+preview!.versions[i]+'版）').join('、')||'无'}}，排除 {{preview.omitted}} 条。{{preview.excluded.join('')}}</p>
        <p>预计输入 {{preview.quote.request.input}} Token · 最大输出 {{preview.quote.request.output}} Token · 预留 {{preview.quote.estimate}} {{preview.quote.price.accounting}}</p>
        <p>输入按 UTF-8 字节数和协议开销估算，实际用量以服务回传为准。</p>
        <pre>{{JSON.stringify(preview.payload,null,2)}}</pre>
      </section>
    </template>
  </dialog>
</template>
<style scoped>
.request-line {display:flex;max-width:940px;margin:0 auto;align-items:center}
.request-line button:first-child {flex:1;min-width:0;font-size:12px;justify-content:start;padding:6px 2px}
.request-line b,.request-line strong,.request-line span {overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
.request-line b {max-width:34%;color:var(--accent)}
.request-line strong {margin-left:auto;color:var(--body);font-weight:400}
.request-line svg {flex:none;width:15px;color:var(--accent)}
.request-sheet {max-height:88vh;width:min(620px,94vw);background:var(--raised);color:var(--ink);border:1px solid var(--edge);border-radius:14px;padding:20px;line-height:1.65;overflow:auto;overflow-wrap:anywhere}
.request-sheet::backdrop {background:#080914aa}
.request-sheet h2 {flex:1}
.request-sheet h3 {font-size:15px;margin:18px 0 6px}
.request-sheet .row {flex-wrap:wrap}
.request-sheet select,.request-sheet pre {max-width:100%;min-width:0;background:var(--input);color:var(--body);border:1px solid var(--edge);border-radius:8px;padding:7px}
.request-sheet pre {white-space:pre-wrap;user-select:text;font-size:13px}
.request-sheet select:first-child {flex:1}
.request-sheet label {display:block;margin:9px 0;white-space:pre-wrap}
.request-sheet input {margin:0 8px 0 0}
.request-sheet button.allow {color:var(--on-action);background:var(--action)}
.request-sheet strong {color:var(--warn)}
@container chat (max-width:620px){.request-line span{display:none}}
</style>
