import { groups, type Archive } from './profiles.ts'

export const empty='00000000-0000-0000-0000-000000000000'
export const personKeys=['name',...Object.keys(groups)]
export const worldKeys=['name','background','rules']
export const labels:Record<string,string>={...groups,name:'名称',background:'背景与建议',rules:'世界规则',a:'方向一',b:'方向二',c:'方向三'}
export const purposes={Directions:'构思方向',CreateCharacter:'生成角色档案',ReviseCharacter:'补全角色档案',InitializeWorld:'生成世界设定'}
export type Purpose=keyof typeof purposes
export type Target={provider:string,model:string}
export type Content={name:string,idea:string,focus:string,background:string,rules:string,isMain:boolean,
  avatar:string|null,portrait:string|null,archive:Archive|null}
export type Draft={id:string,revision:string,kind:string,cardId:string|null,baseRevision:string|null,content:Content}
export type DraftLink={id:string,taskId:string,kind:'person'|'world'}
export function needsIdeaChoice(d:Draft){
  return d.kind==='person' && !d.cardId && !!d.content.idea.trim() &&
    !!d.content.archive?.fragments.every(f=>!f.text.trim())
}
// 恢复副本只记录作者尚未确认落库的文本，不传整个档案、授权状态或模型参数。
export function creationTexts(m:Content){
  const fields:Record<string,string>={'名称':m.name,'灵感与补充要求':m.idea}
  if(!m.archive)return {...fields,'世界背景':m.background,'世界规则':m.rules}
  fields['已选方向']=m.focus
  const orders:Record<string,number>={}
  for(const f of m.archive.fragments){
    const index=orders[f.section]=(orders[f.section]??0)+1
    fields[labels[f.section]+' · 片段 '+index]=f.text
  }
  return fields
}
export type Preview={id:string,purpose:Purpose,agent:string,address:string,keys:string[],omitted:number,notShared:string[],expires:string,
  payload:{model:string,messages:{role:string,content:string}[]},quote:{service:string,estimate:number,
  request:{input:number,output:number},price:{accounting:string},providerRevision:string,needsConfirmation:boolean}}
export type Job={dismissed:boolean,taskId:string,resultId:string,purpose:Purpose,stage:string,notice:string,accepted:string[],created:string,
  notShared?:string[]|null,items:{key:string,before:string,original:string|null,after:string,state:string}[],online:boolean,service:string,model:string,
  estimate:number,currency:string,amount:number|null,billing:string}

// 比较共同前后缀。只突出能确定的变化，不推断事实或按 UTF-16 拆开代理对。
export function textChange(before:string,after:string){
  const a=Array.from(before),b=Array.from(after)
  const n=Math.min(a.length,b.length)
  let left=0,right=0
  while(left<n && a[left]===b[left])left++
  while(right<n-left && a[a.length-1-right]===b[b.length-1-right])right++
  return {prefix:a.slice(0,left).join(''),removed:a.slice(left,a.length-right).join(''),
    added:b.slice(left,b.length-right).join(''),suffix:a.slice(a.length-right).join('')}
}
export type Previous={id:string,revision:string,resultId:string,items:{key:string,text:string}[]}
export function previousFill(d:Draft,job:Job,keys:string[],next:Draft):Previous|undefined{
  if(d.id!==next.id || d.revision===next.revision || job.purpose==='Directions' || !keys.length)return
  const items=keys.map(key=>job.items.find(i=>i.key===key && i.state==='ready'))
  if(items.some(i=>!i))return
  return {id:d.id,revision:next.revision,resultId:job.resultId,items:items.map(i=>({key:i!.key,text:i!.before}))}
}

export function selectedKeys(job:Job){
  return job.items.filter(x=>x.state==='ready').map(x=>x.key)
}
export function totals(jobs:Job[]){
  const sums=new Map<string,{paid:number,unknown:number}>()
  for(const j of jobs){
    const key=(j.online?'在线':'模拟')+' · '+j.currency
    const value=sums.get(key)??{paid:0,unknown:0}
    if(j.billing==='settled' && j.amount!=null) value.paid+=j.amount
    else if(j.billing!=='released') value.unknown++
    sums.set(key,value)
  }
  return [...sums].map(([k,v])=>k+' '+Number(v.paid.toFixed(8))+(v.unknown?' · '+v.unknown+' 笔未结算':''))
}

export function readyChoices(job:Job,keys:string[]){
  const ready=selectedKeys(job)
  return keys.filter(key=>ready.includes(key))
}

// 恢复当前稿时先找仍可操作的结果，不把已经处理过的方向当成待填入的档案。
export function pendingResult(j:Job){
  return !j.dismissed && !(j.purpose==='Directions' && j.accepted.length) &&
    (j.stage!=='finished' || j.items.some(i=>i.state==='ready' || i.state==='conflict'))
}
export function pendingJob(jobs:Job[]){
  return jobs.find(pendingResult)
}

export function resultSummary(j:Job){
  if(j.dismissed)return '已收起'
  if(j.stage!=='finished')return j.stage==='reserved'?'等待发送':'生成与结算中'
  const ready=selectedKeys(j).length
  const conflicts=j.items.some(i=>i.state==='conflict')
  if(j.purpose==='Directions'){
    if(j.accepted.length)return '已选用 · '+j.accepted.map(k=>labels[k]).join('、')+
      (ready?' · 回看或改选':j.items.length?' · 仅回看':j.notice?' · '+j.notice:'')
    if(ready)return '待选方向'
  }else{
    if(ready)return ready+' 项待填入'
    if(!conflicts && j.accepted.length)return '曾填入草稿 · '+j.accepted.length+' 项'
  }
  return conflicts?'手稿已变，需核对':j.notice?'查看提示':'没有待填项'
}

export function creationStep(person:boolean,hasDirection:boolean,editing:boolean,preview?:Purpose,job?:Job){
  if(preview)return preview==='Directions'?'direction':'generate'
  if(job){
    if(job.purpose==='Directions')return job.accepted.length?'generate':'direction'
    if(job.stage!=='finished')return 'generate'
    if(job.items.some(i=>i.state==='ready' || i.state==='conflict'))return 'review'
    return job.accepted.length?'save':'generate'
  }
  return person && !hasDirection && !editing?'direction':'generate'
}
