<script setup lang="ts">
import { nextTick, ref, watch } from 'vue'
import { Expand } from '@lucide/vue'
defineOptions({inheritAttrs:false})
const props=defineProps<{id:string;title:string;full?:boolean}>()
const viewer=ref<HTMLDialogElement>(), open=ref(false), zoom=ref(false), failed=ref(false)
const pane=ref<HTMLElement>()
let drag:{id:number;x:number;y:number;left:number;top:number}|undefined
let moved=false
async function scale(){
  zoom.value=!zoom.value
  await nextTick()
  const box=pane.value
  if(!box)return
  box.scrollTo((box.scrollWidth-box.clientWidth)/2,(box.scrollHeight-box.clientHeight)/2)
  box.focus({preventScroll:true})
}
function begin(e:PointerEvent){
  moved=false
  if(!zoom.value || e.button!==0 || !pane.value || !e.isPrimary)return
  const box=pane.value
  drag={id:e.pointerId,x:e.clientX,y:e.clientY,left:box.scrollLeft,top:box.scrollTop}
  ;(e.currentTarget as HTMLElement).setPointerCapture(e.pointerId)
}
function pan(e:PointerEvent){
  if(!drag || e.pointerId!==drag.id)return
  const x=e.clientX-drag.x,y=e.clientY-drag.y
  if(!moved && Math.hypot(x,y)<4)return
  moved=true
  pane.value?.scrollTo(drag.left-x,drag.top-y)
}
watch(()=>props.id,()=>{failed.value=false;viewer.value?.close()})
</script>
<template>
  <button type="button" class="art" v-bind="$attrs" :aria-label="'查看'+title" @click="open=true;zoom=false;viewer?.showModal()">
    <span v-if="failed">图片不可用</span>
    <img v-else loading="lazy" :src="'/api/images/'+id+(full?'':'?small=true')" :alt="title" @error="failed=true"/>
    <Expand v-if="full && !failed" aria-hidden="true"/>
  </button>
  <dialog ref="viewer" @close="open=false;drag=undefined" class="lightbox" :aria-label="title" @click.self="viewer?.close()" @keydown.esc.stop>
    <div>
      <span>{{zoom?'原大 · 可拖动或用方向键平移':'适应窗口'}}</span>
      <button type="button" data-zoom :disabled="failed" @click="scale">{{zoom?'适应窗口':'查看原大'}}</button>
      <button type="button" @click="viewer?.close()">关闭</button></div>
    <section ref="pane" tabindex="0" :aria-label="title">
      <span v-if="failed">原图缺失或损坏，请核对本机资料或备份。</span>
      <img v-else-if="open" @error="failed=true" :class="{zoom}" :src="'/api/images/'+id" :alt="title"
        draggable="false" @pointerdown="begin" @pointermove="pan" @lostpointercapture="drag=undefined" @click="!moved && scale()"/>
    </section>
  </dialog>
</template>
<style scoped>
.art {display:grid;grid-template:100% / 100%;place-items:center;position:relative;width:74px;height:82px;background:#10121e;color:#ccc2ea;overflow:hidden;padding:0;border-radius:10px}
.art img {width:100%;height:100%;min-width:0;min-height:0;object-fit:cover;object-position:50% 28%}
.art svg {position:absolute;right:14px;top:14px;width:34px;height:34px;padding:8px;background:#111424ba;color:white;border-radius:8px}
.lightbox {border:1px solid #514766;background:#0d0e17;border-radius:14px;width:92vw;height:90vh;padding:0;color:white}
.lightbox[open] {display:grid;grid-template: auto minmax(0,1fr) / minmax(0,1fr)}
.lightbox::backdrop {background:#070812de}
.lightbox div {display:flex;align-items:center;gap:6px;padding:8px 12px;flex-wrap:wrap}
.lightbox div span {margin-right:auto;color:var(--secondary)}
.lightbox section {display:grid;grid-template:100% / 100%;place-items:safe center;overflow:auto;padding:0;overscroll-behavior:contain}
.lightbox section:focus-visible {outline-offset:-3px}
.lightbox img {width:100%;height:100%;min-width:0;min-height:0;object-fit:contain;cursor:zoom-in;user-select:none}
.lightbox .zoom {width:auto;height:auto;max-width:none;max-height:none;cursor:grab;touch-action:none}
.lightbox .zoom:active {cursor:grabbing}
</style>
