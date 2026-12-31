export type Display={left:boolean;immersive:boolean;muted:boolean;pinned:boolean}
export type GroupPerson={period?:string;residence?:string;understanding?:string;id:string;label:string;medium:string;avatar:string|null;mine:boolean;privateId:string|null;joined:number}
export type GroupTarget={provider:string;model:string}
export type GroupRoutes={models:{target:GroupTarget;service:string}[];effective:GroupTarget|null;service:string;source:string;excluded:string[];problem:string|null;off:boolean}
export type GroupProgress={id:string;inputId:string;state:string;delivered:number;total:number;charge:string|null;amount:number|null;currency:string|null
  mode:'demo'|'online';retryable:boolean;rewrite:string|null;service:string|null;model:string|null;estimate:number|null}
export type GroupDetail={limits?:string;origin:string;rules:string;stamp:string;members:GroupPerson[];model:string;round:GroupProgress|null;canReply:boolean;routes:GroupRoutes;retry?:string|null}
export type Room={cross?:boolean;group?:boolean;editRevision?:number;detail?:GroupDetail;display:Display;unread:number;visibleLast:number;id:string;actorId:string;label:string;me:string;world:string;branch:string;edition:number
  portrait:string|null;avatar:string|null;myAvatar:string|null;recent:string|null;time:string|null;recentMode?:'online'|'demo'|'self';last:number;history:number
  archived:boolean;ownArchived:boolean;archiveReason:string|null}
export type Line={life?:boolean;channel?:'online'|'demo'|'self';originalTarget?:GroupTarget|null;origin?:string;senderId?:string;id:string;version:number;sequence:number;mine:boolean;label:string;avatar:string|null;text:string;time:string;mode:'demo'|'online'|'group'}
export type Rewrite={messageId:string;version:number;history:number;last:number}
export type GroupRewrite={target:Rewrite;line:Line}
export type GroupResponse={operationId:string;conversationId:string;inputId:string;proof:string;confirmCost:boolean;cost?:string;approve:boolean}
export type Progress={rewrite?:Rewrite;target?:string;id:string;messageId:string;state:'candidate'|'waiting'|'stopped'|'stale'|'failed';text:string;notice:string;charge:string|null;canRetry:boolean;mode?:'demo'|'online'}
export type Draft={mode?:'demo'|'online'|'group';conversationId:string;revision:number;text:string;caret:number;anchor:number;alignEnd:boolean}
export type Usage={model:string;service:string;state:string;estimate:number;amount:number|null;currency:string;tokens:{input:number;output:number;cached:number|null}|null}
export type Page={room:Room;onlineInput:Draft;usage?:Usage;items:Line[];progress:Progress|null;input:Draft;more:boolean}
export type Send={rewrite?:Rewrite;mode?:'online'|'group';stamp?:string;preview?:string;cost?:string;operationId:string;messageId:string;conversationId:string;text:string;revision:number;retry?:string;approved?:number;budget?:string}

export function sendKey(event:Pick<KeyboardEvent,'key'|'keyCode'|'isComposing'|'ctrlKey'|'altKey'|'shiftKey'|'metaKey'|'repeat'>,enter:boolean,composing:boolean){
  return event.key==='Enter' && !event.isComposing && !composing && event.keyCode!==229 && !event.repeat &&
    !event.altKey && !event.shiftKey && !event.metaKey && event.ctrlKey!==enter
}

export const demoTarget:GroupTarget={provider:'00000000-0000-0000-0000-000000000000',model:'demo'}
export function sameTarget(a?:GroupTarget|null,b?:GroupTarget|null){
  return !!a && a.provider===b?.provider && a.model===b.model
}
export function historyChanged(next:Room,current:Room){
  return current.group?next.editRevision!==current.editRevision:next.history!==current.history
}
export function combine(lines:Line[],page:Page,current:Room){
  if(page.room.id!==current.id) return lines
  // 群资料版本变化不改写已送达的历史，也不能丢掉已加载的旧页。
  if(historyChanged(page.room,current)) return page.items
  const unique=new Map(lines.map(m=>[m.id,m]))
  for(const m of page.items)unique.set(m.id,m)
  return [...unique.values()].sort((a,b)=>a.sequence-b.sequence)
}

export function visibleRooms(rooms:Room[],query:string){
  const needle=query.trim().toLowerCase()
  return rooms.filter(r=>[r.label,r.world,r.branch,r.id.slice(0,6)].some(t=>t.toLowerCase().includes(needle)))
}

export function performanceParts(text:string){
  return text.split(/(【[^【】\n]+】|（[^（）\n]+）|\*[^*\n]+\*)/u).filter(Boolean)
    .map(value=>({value,kind:/^【[^【】\n]+】$/u.test(value)?'scene':/^(?:（[^（）\n]+）|\*[^*\n]+\*)$/u.test(value)?'action':'dialogue'}))
}
