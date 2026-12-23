import { watch, type Ref } from 'vue'
import { connected } from './service'

export type Quote={providerRevision:string,service:string,request:{id:string,provider:string,model:string,test:string|null,input:number,output:number},
  estimate:number,needsConfirmation:boolean,price:{accounting:string,kind:string}}
export type Entry={day:string,outcome:string,state:string,tokens:{manual:boolean}|null,details:{quote:Quote,started:string}}
const tests=[{id:'plain',label:'普通文本'},{id:'stream',label:'流式输出'},{id:'json',label:'结构化 JSON'}]

export function verification(entries:Entry[],provider?:{id:string,revision:string},model?:string){
  return tests.map(t=>{
    const row=entries.find(r=>{
      const q=r.details.quote
      return q.request.test===t.id && q.request.provider===provider?.id &&
        q.providerRevision===provider?.revision && q.request.model===model
    })
    const ok=row?.outcome==='成功'
    const usage=!!row?.tokens && !row.tokens.manual
    return {...t,date:row?.day,ok:ok&&usage,result:!row?'未验证':ok?'回复通过':row.outcome,
      usage:!row?'—':usage?'已返回':'未返回'}
  })
}

export function pollWhileRunning(running:Ref<boolean>,update:()=>Promise<void>){
  watch([running,connected],([active,online],_,cleanup)=>{
    if(!active||!online)return
    let pending=false
    const timer=setInterval(async()=>{
      if(pending)return
      pending=true
      try { await update() } finally { pending=false }
    },2000)
    cleanup(()=>clearInterval(timer))
  },{immediate:true})
}
