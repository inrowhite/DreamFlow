import { test } from 'node:test'
import assert from 'node:assert/strict'
import { budgetBlock, budgetIssue, modelIssue, money, sample, testUsage, tokenIssue, trialIssue } from '../modelSettings.ts'

const budget={revision:'v1',daily:2,monthly:10,reminder:0.1,backgroundLimit:0,testLimit:0,currency:'CNY',cnyPerUsd:null}
const report={budget,today:{remaining:0.2,background:0},month:{remaining:1},entries:[],incomplete:false}
const quote={budgetRevision:'v1',request:{background:false,test:null,provider:'A'},estimate:0.2,price:{accounting:'CNY'}}

test('金额保留币种、小数和非零极小值',()=>{
  assert.equal(money(0,'CNY'),'¥0.00')
  assert.equal(money(0.06678,'USD'),'$0.06678')
  assert.equal(money(1e-28,'CNY'),'¥0.'+'0'.repeat(27)+'1')
})

test('试算按所选模型给出输入和最大输出范围，修改后重新检查',()=>{
  assert.match(tokenIssue(sample,1000,8193),/1 到 8192/)
  assert.match(tokenIssue(sample,128000,512),/1 到 127488/)
  assert.equal(tokenIssue(sample,127488,512),'')
  const custom={...sample,context:100,output:99}
  assert.equal(tokenIssue(custom,1,99),'')
  assert.match(tokenIssue(custom,2,99),/1 到 1 /)
  assert.match(tokenIssue(custom,0,50),/1 到 50/)
  assert.match(tokenIssue(custom,1,0.1),/整数/)
  assert.match(tokenIssue(custom,'',1),/整数/)
})

test('预算、次数和手动汇率采用后端契约范围',()=>{
  assert.equal(budgetIssue(budget),'')
  assert.equal(budgetIssue({...budget,backgroundLimit:1000000,testLimit:100000000,cnyPerUsd:0.0001}),'')
  assert.equal(budgetIssue({...budget,cnyPerUsd:10000}),'')
  assert.match(budgetIssue({...budget,cnyPerUsd:0.00001}),/0.0001 到 10000/)
  assert.match(budgetIssue({...budget,monthly:100000001}),/每月硬预算/)
  assert.match(budgetIssue({...budget,reminder:''}),/单次提醒阈值/)
  assert.match(budgetIssue({...budget,backgroundLimit:0.2}),/整数/)
  assert.match(budgetIssue({...budget,daily:-1}),/每日硬预算/)
})

test('日月额度为零或已耗尽均拦截，正余额恰好覆盖预留则放行',()=>{
  const free={...quote,estimate:0}
  assert.match(budgetBlock({...report,budget:{...budget,daily:0}},free),/每日硬预算为零/)
  assert.match(budgetBlock({...report,budget:{...budget,monthly:0}},free),/每月硬预算为零/)
  assert.match(budgetBlock({...report,today:{remaining:0}},free),/每日硬预算不足/)
  assert.match(budgetBlock({...report,month:{remaining:-1}},free),/每月硬预算不足/)
  assert.match(budgetBlock(report,{...quote,estimate:0.200001}),/每日硬预算不足.*0.20/)
  assert.match(budgetBlock({...report,month:{remaining:0.1}},quote),/每月硬预算不足/)
  assert.equal(budgetBlock(report,quote),'')
  assert.match(budgetBlock(report,{...quote,budgetRevision:'v0'}),/预算已变化/)
})

test('后台次数和待核对保护不影响手动试算',()=>{
  const background={...quote,request:{...quote.request,background:true}}
  assert.match(budgetBlock(report,background),/后台次数/)
  assert.match(budgetBlock({...report,incomplete:true},background),/历史用量/)
  assert.equal(budgetBlock({...report,incomplete:true},quote),'')
  assert.equal(budgetBlock({...report,budget:{...budget,backgroundLimit:1}},background),'')
})

test('兼容性测试独立限额只累计同一供应商同币种的已用和预留，忽略释放项',()=>{
  const request={...quote.request,test:'plain'}
  const check={...quote,request,estimate:0.1}
  const entry=(state,q,amount=null)=>({state,details:{quote:q},amount})
  const ledger={...report,budget:{...budget,testLimit:0.3},entries:[
    entry('released',check),entry('pending',quote),entry('settled',check,0.1),
    entry('pending',{...check,price:{accounting:'USD'}}),
    entry('sent',{...check,request:{...request,provider:'B'}}),entry('reserved',check)
  ]}
  assert.match(budgetBlock(report,check),/累计上限为零/)
  assert.deepEqual(testUsage(ledger,'A'),{used:0.2,count:2})
  assert.equal(budgetBlock(ledger,check),'')
  assert.match(budgetBlock(ledger,{...check,estimate:0.1001}),/供应商测试额度不足/)
  assert.equal(budgetBlock(ledger,quote),'')
})

test('模型未知价和缺汇率需补齐，明确免费模型无需汇率',()=>{
  const model={...sample,currency:'USD'}
  assert.match(modelIssue({...model,pricing:'unknown'},budget),/价格未知/)
  assert.match(modelIssue(model,budget),/手动汇率/)
  assert.equal(modelIssue({...model,pricing:'free'},budget),'')
  assert.equal(modelIssue(model,{...budget,cnyPerUsd:7}),'')
})

test('试聊的能力与上限检查保留实际 Agent 配置',()=>{
  const actor={output:512,json:true}
  assert.match(trialIssue({...sample,output:256},actor,true),/1 至 256/)
  assert.match(trialIssue({...sample,streaming:false},actor,true),/流式/)
  assert.match(trialIssue({...sample,structured:false},actor,false),/结构化/)
  assert.equal(trialIssue({...sample,output:512},actor,true),'')
  assert.equal(actor.output,512)
})
