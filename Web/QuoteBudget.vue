<script setup lang="ts">
import { computed } from 'vue'
import { LockKeyhole } from '@lucide/vue'
import { money, pricing, testUsage, type Quote, type Report } from './modelSettings'

const props=defineProps<{quote:Quote,report:Report,blocked:string,online?:boolean}>()
const amount=(n:number)=>money(n,props.report.budget.currency)
const testTotal=computed(()=>testUsage(props.report,props.quote.request.provider))
</script>

<template>
  <div class="quote-budget">
    <b :class="online?'risk':'local'">{{online?'在线请求 · 可能计费':'本地示例 · 不扣费'}}</b>
    <b> · {{online?'预计':'模拟'}}预留 {{money(quote.estimate,quote.price.accounting)}}</b>
    <p>预计输入 {{quote.request.input}} · 最多输出 {{quote.request.output}} Token · {{pricing[quote.price.kind]}} · {{quote.price.currency}} → {{quote.price.accounting}} × {{quote.price.rate}}</p>
    <p>今日剩余 {{amount(report.today.remaining)}}（已预留 {{amount(report.today.held)}}） · 本月剩余 {{amount(report.month.remaining)}}（已预留 {{amount(report.month.held)}}）</p>
    <p v-if="quote.request.test">TP-03 本家累计已用与预留约 {{amount(Number(testTotal.used.toPrecision(15)))}} · 上限 {{amount(report.budget.testLimit)}}</p>
    <p v-if="!quote.request.background" :role="quote.needsConfirmation?'alert':undefined">单次提醒 {{amount(report.budget.reminder)}}{{quote.needsConfirmation?' · 超过单次提醒阈值，确认不能突破硬预算。':''}}</p>
    <p v-if="blocked" role="alert" data-blocked><LockKeyhole aria-hidden="true"/> {{blocked}}</p>
    <slot/>
  </div>
</template>

<style scoped>
.quote-budget { margin-top:16px; padding-top:14px; border-top:1px solid var(--edge) }
.quote-budget [role=alert] { color:var(--warn) }
.quote-budget svg { vertical-align:middle }
</style>
