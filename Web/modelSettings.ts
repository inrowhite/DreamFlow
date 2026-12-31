export type SettingsSection='models'|'agents'|'billing'|'online'
export type Budget={revision:string,currency:string,cnyPerUsd:number|null,daily:number,monthly:number,
  reminder:number,backgroundLimit:number,testLimit:number}
type Totals={settled:number,held:number,tokens:number,background:number,pending:number,used:number,remaining:number}
export type Meter={input:number,output:number,cached:number|null,manual?:boolean,reasoning?:number|null}
export type Quote={providerRevision:string,budgetRevision:string,service:string,
  request:{id:string,provider:string,model:string,test:string|null,input:number,output:number,background:boolean},
  estimate:number,needsConfirmation:boolean,
  price:{accounting:string,currency:string,rate:number,input:number,output:number,cache:number|null,kind:string}}
export type Entry={id:string,day:string,state:string,outcome:string,tokens:Meter|null,amount:number|null,
  durationMs:number|null,details:{started:string,quote:Quote,origin?:{taskId:string,owner:{purpose:string,agentId?:string,objectId?:string,objectRevision?:string}}}}
export type Report={day:string,budget:Budget,today:Totals,month:Totals,entries:Entry[],incomplete:boolean}
export type Model={modelId:string,context:number,output:number,pricing:string,currency:string,streaming:boolean,structured:boolean}
export type Provider={thinkingModes:Record<string,string>,id:string,revision:string,configured:boolean,
  spec:{name:string,address:string,models:Model[]}}
export const sample:Model={modelId:'demo',context:128000,output:8192,pricing:'priced',currency:'CNY',streaming:true,structured:true}
export const pricing:Record<string,string>={priced:'已知单价',free:'明确零价',ceiling:'按保守上限估算',unknown:'价格未知'}

export function money(amount:number,currency:string) {
  const prefix=currency==='USD'?'$':currency==='CNY'?'¥':currency+' '
  // 极小的非零费用也保留有效数字，不能显示为 0.00。
  return prefix+(amount!==0 && Math.abs(amount)<0.000001 ? amount.toLocaleString('zh-CN',{maximumSignificantDigits:17}) :
    amount.toLocaleString('zh-CN',{minimumFractionDigits:2,maximumFractionDigits:20}))
}

export function tokenIssue(model:Model,input:number,output:number) {
  const maxOutput=Math.min(model.output,model.context-1)
  if(!Number.isInteger(output)||output<1||output>maxOutput)
    return '预留输出须为 1 到 '+maxOutput+' 之间的整数，单位为 Token。'
  const maxInput=model.context-output
  if(!Number.isInteger(input)||input<1||input>maxInput)
    return '预计输入须为 1 到 '+maxInput+' 之间的整数。模型上下文共 '+model.context+' Token，已为输出预留 '+output+'。'
  return ''
}

export function modelIssue(model:Model,budget:Budget|undefined) {
  if(model.pricing==='unknown')return '价格未知，请在「模型供应商」填写单价、保守上限或明确零价。'
  if(budget && model.pricing!=='free' && model.currency!==budget.currency && budget.cnyPerUsd==null)
    return '模型和账本币种不同，请在预算中填写手动汇率（0.0001 到 10000）。'
  return ''
}

export function trialIssue(model:Model,agent:{output:number,json:boolean},stream:boolean) {
  if(agent.output>model.output)
    return 'Agent 的单次输出超过模型上限，请在「Agent 与试聊」调整到 1 至 '+model.output+' Token，或换用其他模型。'
  if(stream&&!model.streaming)return '模型未声明流式能力，请取消勾选「流式回复」或更换模型。'
  if(agent.json&&!model.structured)return '模型未声明结构化输出能力，请调整 Agent 的 JSON 设置或更换模型。'
  return ''
}

export function budgetIssue(budget:Budget) {
  for(const key of ['daily','monthly','reminder','testLimit'] as const){
    const value=budget[key]
    if(!Number.isFinite(value)||value<0||value>100000000)
      return ({daily:'每日硬预算',monthly:'每月硬预算',reminder:'单次提醒阈值',testLimit:'TP-03 每家累计上限'})[key]+
        '须在 0 到 100000000 '+budget.currency+' 之间。'
  }
  if(!Number.isInteger(budget.backgroundLimit)||budget.backgroundLimit<0||budget.backgroundLimit>1000000)
    return '每日后台次数上限须为 0 到 1000000 之间的整数。'
  if(budget.cnyPerUsd!=null&&(!Number.isFinite(budget.cnyPerUsd)||budget.cnyPerUsd<0.0001||budget.cnyPerUsd>10000))
    return '手动汇率须在 0.0001 到 10000 之间。'
  return ''
}

// TP-03 跨月累计同一配置 ID、同一记账币种的测试。预览只提示，最终预留由网关裁决。
export function testUsage(report:Report,provider:string) {
  let used=0,count=0
  for(const row of report.entries){
    const q=row.details.quote
    if(row.state==='released'||!q.request.test||q.request.provider!==provider||q.price.accounting!==report.budget.currency) continue
    used+=row.amount??q.estimate
    count++
  }
  return {used,count}
}

export function budgetBlock(report:Report,quote:Quote) {
  const {budget,today,month}=report
  if(quote.budgetRevision!==budget.revision)return '预算已变化，请刷新后重新预览。'
  if(quote.request.background){
    if(report.incomplete)return '历史用量待核对，后台已暂停。请取消勾选「模拟后台请求」后手动试算。'
    if(today.background>=budget.backgroundLimit)
      return '今日后台次数已达上限（'+today.background+' / '+budget.backgroundLimit+'）。可改为手动试算或调整后台次数。'
  }
  if(quote.request.test){
    if(budget.testLimit===0)return 'TP-03 每家累计上限为零。请先在在线预算中设置测试额度。'
    const {used,count}=testUsage(report,quote.request.provider)
    // 累计金额恰好到限时允许提交，避免浮点误差误拦等额请求。
    const total=used+quote.estimate
    if(total-budget.testLimit>Number.EPSILON*total*(count+1))
      return 'TP-03 供应商测试额度不足，请核对已用与预留，或调整每家累计上限。'
  }
  for(const [name,limit,remaining] of [['每日',budget.daily,today.remaining],['每月',budget.monthly,month.remaining]] as const){
    if(limit===0)return name+'硬预算为零，已关闭新增调用。请先设置额度并保存。'
    if(remaining<=0||quote.estimate>remaining)
      return name+'硬预算不足，剩余 '+money(remaining,budget.currency)+'。请降低预计用量或调整预算后重新预览。'
  }
  return ''
}
