export type Look = {version:{id:string;number:number;kind:string;instanceId:string|null;cardId:string|null;slot:string;
  name:string;description:string;portrait:string|null;avatar:string|null;inherit:boolean};album:string[]}
export const portrait=(look?:Look)=>look?.version.portrait??look?.version.avatar
export const avatar=(look?:Look)=>look?.version.avatar??look?.version.portrait
