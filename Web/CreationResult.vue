<script setup lang="ts">
import { computed } from 'vue'
import { Check, TriangleAlert } from '@lucide/vue'
import { labels, purposes, textChange, type Job } from './creation'

const props=defineProps<{job:Job,dirty:boolean,undone:string[]}>()
const changes=computed(()=>props.job.items.map(item=>({...item,delta:textChange(item.before,item.after)})))
const filled=computed(()=>props.job.accepted.filter(k=>!props.undone.includes(k)))
const choices=defineModel<string[]>({required:true})
defineEmits<{fill:[key:string],dismiss:[]}>()
</script>

<template>
  <section class="result" :data-job="job.purpose">
    <div class="line spread">
      <b>{{purposes[job.purpose]}} · {{job.model}}</b>
      <small>{{new Date(job.created).toLocaleTimeString()}}</small>
    </div>
    <small>{{job.online?'在线调用 · '+job.service:'本地示例 · 不扣费'}} · {{job.currency}} {{job.amount??job.estimate}} {{!job.online?'模拟用量':job.billing==='settled'?'已结算':job.billing==='released'?'已释放预留':'预估 · 未结算'}}</small>
    <p v-if="job.stage!=='finished'" role="status">{{job.stage==='reserved'?'等待发送…':'正在生成，收齐后显示建议…'}}</p>
    <template v-else>
      <p v-if="job.notice" class="warn">{{job.notice}}</p>
      <template v-if="job.purpose==='Directions'">
        <p v-if="job.accepted.length" class="done">这笔记录上次选了{{job.accepted.map(k=>labels[k]).join('、')}}。</p>
        <p v-else-if="job.items.length">选择一个方向，或勾选多个方向融合。选好后还可以改写。</p>
        <small v-if="job.items.length">原文在本机临时保留 24 小时，保存角色或放弃草稿后清除。</small>
        <label v-for="i in job.items" class="route" :key="i.key" :class="{picked:choices.includes(i.key)}">
          <span class="line"><input type="checkbox" :data-path="i.key" :value="i.key" v-model="choices"
            :disabled="i.state!=='ready'"/>{{labels[i.key]}}
            <small class="warn" v-if="i.state==='conflict'">方向已变，请重新核对</small>
          </span>
          <p>{{i.after}}</p>
        </label>
      </template>
      <template v-else>
        <p v-if="filled.length" class="done"><Check/>曾填入草稿 · {{filled.map(k=>labels[k]).join('、')}}</p>
        <p v-if="undone.length" class="warn">已撤回 · {{undone.map(k=>labels[k]).join('、')}}。原建议已处理。</p>
        <p v-if="job.notShared?.length && job.items.length" class="omitted"><TriangleAlert/>
          {{job.notShared.map(k=>labels[k]).join('、')}}的原文{{job.purpose==='InitializeWorld'?'':'（档案组只指首段）'}}未作为参考，请核对遗漏。
        </p>
        <div v-for="i in changes" :key="i.key" class="diff" :data-diff="i.key">
          <div class="line spread">
            <b>{{labels[i.key]}}<template v-if="i.state==='ready'"> · {{i.before?(job.purpose==='InitializeWorld'||i.key==='name'?'替换':'替换首段'):'新增'}}</template></b>
            <button v-if="i.state==='ready'" :data-adopt="i.key" :disabled="dirty" @click="$emit('fill',i.key)">{{i.before?'替换此项':'填入此项'}}</button>
            <small v-else :class="{warn:i.state==='conflict'}">{{i.state==='conflict'?'原稿已变，请重新核对':i.state==='same'?'与原稿相同':undone.includes(i.key)?'已撤回':'已处理'}}</small>
          </div>
          <template v-if="i.state!=='accepted'">
            <template v-if="i.original!==null && i.original!==i.before">
              <small>生成前</small><p>{{i.original||'空白'}}</p>
            </template>
            <div v-if="i.before && i.before!==i.after" class="before">
              <small>{{i.delta.removed?'− 替换将移除标记文字':'当前手稿'}}{{job.notShared?.includes(i.key)?' · 原文未作为参考':''}}</small>
              <p>{{i.delta.prefix}}<del v-if="i.delta.removed">{{i.delta.removed}}</del>{{i.delta.suffix}}</p>
            </div>
            <div class="proposed" :class="{retained:!i.delta.added}">
              <small>{{i.delta.added?'＋ AI 建议':'＝ 建议保留'}}</small>
              <p>{{i.delta.prefix}}<ins v-if="i.delta.added">{{i.delta.added}}</ins>{{i.delta.suffix}}</p>
            </div>
          </template>
        </div>
      </template>
      <button v-if="job.purpose!=='Directions' || !job.accepted.length" data-dismiss @click="$emit('dismiss')">{{job.items.length?'放弃剩余建议':'收起这笔记录'}}</button>
    </template>
  </section>
</template>
<style scoped src="./people.css"></style>
<style scoped>
.result,.diff,.route {display:grid;gap:10px;grid-template-columns:minmax(0,1fr);min-width:0;overflow-wrap:anywhere}
.result {padding:0}
.result button {justify-self:start}
.result .line button {color:#dbc9ff;background:#392f57;font-weight:600}
.route {cursor:pointer;border:1px solid #504769;border-radius:12px;background:#1c2030;padding:14px}
.route.picked {border-color:#b497fc;background:#362d56}
.route .line {font-weight:600}
.diff {border-top:1px solid #41425a;padding:14px 0 6px}
.before,.proposed,.omitted {display:grid;gap:5px;border-radius:0 8px 8px 0;padding:10px 14px;border-left:3px solid}
.before {background:#33232e;border-color:var(--error)}
.proposed {background:#1c3131;border-color:var(--good)}
.proposed.retained {background:var(--raised);border-color:var(--secondary)}
.omitted {grid-template-columns:auto 1fr;align-items:center;gap:9px;color:var(--warn);background:#332c27}
.before small,del {color:var(--error)}
.proposed small,ins {color:var(--good)}
.retained small {color:var(--secondary)}
.result .diff p,.result .route p {font-size:16px;line-height:1.8;color:var(--body)}
ins {text-decoration:none;background:#32605866}
del {text-decoration-thickness:1px;background:#903a4855}
.result p {margin:0;font-size:14px;line-height:1.7;white-space:pre-wrap;user-select:text}
.result b {color:#ede6ff}
.warn {color:#ffcc92}
.done {color:#79deb9;display:flex;gap:6px;align-items:center}
</style>
