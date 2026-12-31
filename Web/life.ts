import type {GroupTarget as Target} from './chat'

export type Slot={id:string;kind:'work'|'rest'|'date'|'temporary';date:string|null;start:string;end:string;activity:string;place:string;busy:number}
export type LifeProfile={mood:string;until:string|null;focus:string;goal:string;ongoing:string;
  initiative:number;sharing:number;replySpeed?:number;tone?:number;openness?:number;length?:number;
  preference:'any'|'private'|'group';model:Target|null}
export type Actor={id:string;name:string;environment:string;control:string;now:{activity:string;place:string;busy:number;mood:string};
  profile:LifeProfile;slots:Slot[]}
export type Policy={roomId:string;enabled:boolean;quiet:boolean;limit:number;pace:'mixed'|'instant';cooldownMinutes?:number}
export type LifeItem={id:string;revision:string;kind:string;state:string;story:string;place:string;text:string;people:string[];
  personal:{actor:string;feeling:string}[];public:boolean;conflict:boolean;notified:boolean;scene:string[];allowed:string[]}
export type Room={id:string;label:string;group:boolean;actors:string[];stamp:string}
export type Daily={requests:number;limit:number;delivered:number;settled:number;pending:number;currency:string}
export type LifeUsage={simulation:Daily|null;online:Daily|null}
export type LifeQueue={waiting:number;running:number;skipped:number;next:string|null}
export const automaticStates={
  off:'自动互动已关闭',running:'自动互动运行中',paused:'自动互动已暂停',
  limited:'自动互动已达限',pending:'自动互动待核对',invalid:'自动互动授权已失效'
}
export const intervals=[30,60,300,900,1800,3600]
export type AutomaticControl={version:string;state:keyof typeof automaticStates;rooms:string[];intervalSeconds:number;
  canStart:boolean;daily:number;monthly:number;dayHeld:number;monthHeld:number;daySpent:number;monthSpent:number;
  next:string|null;last:string|null;generation:string|null}
export type LifeStatus={branchId:string;revision:string;pending:number;usage:LifeUsage;automatic:boolean;reason:string;
  queue?:LifeQueue;control?:AutomaticControl}
export function validStatus(data:LifeStatus,branch:string,revision?:string){
  if(!data || data.branchId!==branch || !branch || !data.revision || revision!==undefined && data.revision!==revision ||
    !Number.isSafeInteger(data.pending) || data.pending<0 || !data.usage ||
    typeof data.reason!=='string' || typeof data.automatic!=='boolean')return false
  const c=data.control
  // Older snapshots can still supply read-only totals, never an authorization.
  if(!c)return data.automatic===false
  const active=['running','paused','limited','pending'].includes(c.state)
  return typeof c.version==='string' && !!c.version && Object.hasOwn(automaticStates,c.state) &&
    typeof c.canStart==='boolean' && intervals.includes(c.intervalSeconds) &&
    Array.isArray(c.rooms) && c.rooms.length<=64 && c.rooms.every(id=>typeof id==='string' && !!id) &&
    c.rooms.length===new Set(c.rooms).size && [c.next,c.last,c.generation].every(s=>s===null || typeof s==='string') &&
    (active?!!c.generation && c.rooms.length>0:c.generation===null && !c.rooms.length) &&
    data.automatic===(active && c.state!=='paused') &&
    [c.daily,c.monthly,c.dayHeld,c.monthHeld,c.daySpent,c.monthSpent].every(n=>Number.isFinite(n) && n>=0)
}
export type LifeRound={id:string;branchId:string;actorId:string;roomId:string;delivered:number;
  state:'ready'|'running'|'delivering'|'done'|'stale'|'failed'|'cancelled';
  canStop:boolean;notice:string;pending:boolean;background:boolean}
export type LifeView={branchId:string;world:string;branch:string;story:string;stamp:string;paused:boolean;author:boolean;observer?:boolean;
  viewerId:string|null;userId:string;actors:Actor[];rooms:Room[];events:{items:LifeItem[];pending:number};
  policies:Policy[];director:Target|null;actorModel:Target|null;usage:LifeUsage|null;pending:number;rounds?:LifeRound[]}
export type LifePreview={notice:string;id:string|null;service:string;model:string;address:string;messages:{role:string;content:string}[];
  input:number;output:number;estimate:number;currency:string;needsConfirmation:boolean;online:boolean;roomId:string|null;speakerId:string|null;maxLines:number}
export type ModelChoice={name:string;target:Target}
export type LifeAction={action:string;[key:string]:unknown}
export type LifeTab='now'|'schedule'|'events'|'activity'|'social'|'settings'|'automatic'
export const days={work:'工作日',rest:'休息日',date:'指定日期',temporary:'临时安排'}
export const intensity=['低','中','高']
export const activityActions=['enter','act','finish','summary']
export const chooseSpeaker='00000000-0000-0000-0000-000000000000'
export function lifePreferences(p:LifeProfile){
  return {...p,replySpeed:p.replySpeed??1,tone:p.tone??1,openness:p.openness??1,length:p.length??1}
}
export function validSpeaker(view:LifeView,command:LifeAction,quote:LifePreview){
  const actor=view.actors.find(a=>a.id===quote.speakerId)
  const room=view.rooms.find(r=>r.id===quote.roomId)
  if(!actor || !room || !room.actors.includes(actor.id))return false
  const cap=room.group && actor.profile?.sharing===2?3:1
  return Number.isInteger(quote.maxLines) && quote.maxLines>=1 && quote.maxLines<=cap &&
    (command.actorId===chooseSpeaker || command.actorId===quote.speakerId) &&
    (!command.roomId || command.roomId===quote.roomId)
}
export function inProgress(round:LifeRound){
  return ['ready','running','delivering'].includes(round.state)
}
// 从同一份已授权视图匹配完整归属，重复编号、失效身份和无权进入的房间不可恢复控制。
export function visibleRounds(view:LifeView){
  if(!view.author || !Array.isArray(view.rounds))return []
  const counts=new Map<string,number>()
  for(const item of view.rounds)if(item?.id)counts.set(item.id,(counts.get(item.id)??0)+1)
  const result:LifeRound[]=[]
  for(const item of view.rounds){
    if(!item || counts.get(item.id)!==1 || item.branchId!==view.branchId || typeof item.notice!=='string' ||
      !Number.isInteger(item.delivered) || item.delivered<0 || !['ready','running','delivering','done','stale','failed','cancelled'].includes(item.state))continue
    const actor=view.actors.find(a=>a.id===item.actorId)
    if(!actor || !view.rooms.some(r=>r.id===item.roomId && r.actors.includes(actor.id)))continue
    result.push({...item,canStop:item.canStop===true && !view.paused && inProgress(item) && actor.control==='agent'})
  }
  return result
}
export function roundState(r:LifeRound){
  if(r.state==='ready')return '排队中'
  if(r.state==='running')return '处理中'
  if(r.state==='delivering')return '分批送达中'
  if(r.state==='done')return r.delivered?'全部送达':'保持沉默'
  if(r.delivered)return r.state==='cancelled'?'已停止 · 部分送达':'部分送达'
  if(r.state==='cancelled')return '已停止'
  return r.state==='stale'?'已失效':'未送达'
}
export function validDaily(day:Daily|null){
  return !!day && [day.requests,day.limit,day.delivered,day.pending].every(n=>Number.isSafeInteger(n) && n>=0) &&
    typeof day.currency==='string' && !!day.currency && Number.isFinite(day.settled) && day.settled>=0
}
export function fullTime(value:string){return value.length===16?value+':00':value}
export function stampTime(value:string){return value?.replace('T',' ')}
export function person(view:LifeView,id:string){
  if(id===view.userId)return '我'
  const actor=view.actors.find(a=>a.id===id)
  if(!actor)return '未具名人物'
  return view.actors.some(other=>other.id!==id && other.name===actor.name) ? actor.name+' · '+id.slice(0,8) : actor.name
}
export function period(slot:Slot){
  return [days[slot.kind],slot.date,slot.start+'–'+slot.end].filter(Boolean).join(' ')
}
export function adoptSlots(existing:Slot[],suggested:Slot[]){
  const template=(s:Slot)=>s.kind==='work' || s.kind==='rest'
  return [...suggested.filter(template),...existing.filter(s=>!template(s))]
}
export function canRead(v:LifeView,branch:string,viewer:string){
  if(!v || v.branchId!==branch || !v.stamp || !Array.isArray(v.actors) || !Array.isArray(v.events?.items))return false
  if(viewer==='observer')return v.author===false && v.observer===true && v.viewerId===null &&
    !v.actors.length && !v.rooms.length && !v.rounds?.length && !v.pending &&
    v.events.items.every(i=>i.kind==='heard' && i.state==='occurred' && !i.place && !i.people.length &&
      !i.personal.length && !i.scene.length && !i.allowed.length)
  if(v.observer)return false
  return viewer==='author'?v.author===true:v.author===false && !!v.viewerId && v.viewerId===(viewer==='me'?v.userId:viewer)
}
