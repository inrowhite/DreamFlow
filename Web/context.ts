export type Source = { worldId:string; revisionId:string; name:string; number:number }
export type Branch = { id:string; name:string; purpose:'creation'|'life'; isDefault:boolean; sourceBranchId:string|null
  environments:{id:string;source:Source;sourceEnvironmentId:string|null}[] }
export type World = { cover:string|null; id:string; revision:string; peopleRevision:string; isSpace:boolean; isMain:boolean; archived:boolean
  source:Source|null; settings:{id:string;name:string;number:number;background:string;rules:string}; branches:Branch[] }
export type Choice = {id:string;name:string;branches:{id:string;name:string}[]}
export const legacy:Choice[] = [
  { id: '', name: '未选世界', branches: [{ id: '', name: '未选分支' }] },
  { id: 'demo-1', name: '九州仙途 · 示例', branches: [
    { id: 'creation', name: '创作线' }, { id: 'life', name: '生活线' }
  ] },
  { id: 'demo-2', name: '听雨阁 · 示例空间', branches: [
    { id: 'guest', name: '访客生活线' }
  ] }
]
