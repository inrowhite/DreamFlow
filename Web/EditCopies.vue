<script setup lang="ts">
import {ref,watch} from 'vue'
import {api} from './service'

type Copy={id:string;at:string;fields:Record<string,string>}
const props=defineProps<{branch:string;actor:string|null;viewer:string;kind:string}>()
const copies=ref<Copy[]>([]),message=ref(''),removing=ref(''),busy=ref(false)
let serial=0
async function read(){
  const ticket=++serial
  copies.value=[]
  message.value=removing.value=''
  busy.value=false
  const {branch,actor,kind,viewer}=props
  if(!branch || !kind || !viewer)return
  try{
    const rows:Copy[]=await api('edit-copies/'+branch+'?kind='+encodeURIComponent(kind)+
      '&viewer='+encodeURIComponent(viewer)+(actor?'&actor='+actor:''))
    if(ticket===serial)copies.value=rows.filter(row=>row.id!==window.editState?.id)
  }catch{
    if(ticket===serial)message.value='暂时无法核对本机恢复副本，原件已保留。'
  }
}
watch(()=>[props.branch,props.actor,props.kind,props.viewer],read,{immediate:true})
async function remove(id:string){
  if(busy.value)return
  if(removing.value!==id){removing.value=id;return}
  const ticket=serial
  busy.value=true
  try{
    await api('edit-copies/'+id+'/discard',{...props})
    if(ticket===serial)copies.value=copies.value.filter(x=>x.id!==id)
  }catch{if(ticket===serial)message.value='副本未移除，请重新核对。'}
  finally{if(ticket===serial){busy.value=false;removing.value=''}}
}
</script>

<template>
  <div v-if="message" role="alert">{{message}}<button @click="read">重新核对</button></div>
  <details v-for="copy in copies" :key="copy.id" data-edit-copy>
    <summary>核对未保存的输入 · {{new Date(copy.at).toLocaleString()}}</summary>
    <p>这是本机加密保存的恢复副本。对象或版本可能已变化，请核对后手动复制。未恢复任何批准或请求。</p>
    <label v-for="(value,key) of copy.fields" :key="key">{{key}}
      <textarea readonly :value="value" rows="2"/>
    </label>
    <button :disabled="busy" data-discard-edit @click="remove(copy.id)">
      {{removing===copy.id?'确认移除此副本':'移除此副本'}}
    </button>
    <button v-if="removing===copy.id" :disabled="busy" @click="removing=''">保留</button>
  </details>
</template>

<style scoped>
details {margin:6px 0 16px;padding:10px 14px;border:1px solid var(--edge);border-radius:var(--radius)}
summary {cursor:pointer;color:var(--warn)}
p {margin-block:10px;color:var(--body);line-height:1.6}
label {display:grid;gap:4px;margin-block:8px}
textarea {min-width:0;width:100%;resize:vertical;user-select:text}
button {display:inline-flex;color:var(--accent)}
</style>
