export const levels={extra:'路人',normal:'普通',major:'重要',core:'核心'}
export const groups={basic:'基础资料',appearance:'外貌与形象',personality:'性格与行为',history:'背景经历',
  belief:'认知与观念',speech:'表达习惯',life:'日常生活'}
export const visibility={unclassified:'未分类',mixed:'混合资料',public:'公开',private:'本人私有',author:'作者设定'}
export type Section=keyof typeof groups
export type Level=keyof typeof levels
export type Fragment={id?:string;revisionId?:string;section:Section;text:string;visibility:keyof typeof visibility;
  providerId:string|null;providerRevision:string|null}
export type Archive={level:Level;fragments:Fragment[];confirmKnowledge:boolean;confirmService:boolean}
export type Receiver={id:string;revision:string;name:string}
export type Disclosure={subjectId:string;viewerId:string;fragmentId:string;excerpt:string}
export const blank=(section:Section):Fragment=>({section,text:'',visibility:'unclassified',providerId:null,providerRevision:null})
export function draft(level:Level,source:Fragment[],copy:boolean):Archive {
  const fragments=(Object.keys(groups) as Section[]).flatMap(section=>{
    const items=source.filter(x=>x.section===section)
    return items.length?items.map(x=>({...x,...(copy?{providerId:null,providerRevision:null}:{})})):[blank(section)]
  })
  return {level,fragments,confirmKnowledge:false,confirmService:false}
}
export function differences(old:Fragment[],next:Fragment[]) {
  const view=(rows:Fragment[],section:Section)=>JSON.stringify(rows.filter(f=>f.section===section && f.text)
    .map(f=>[f.text,f.visibility,f.providerId,f.providerRevision]))
  return (Object.keys(groups) as Section[]).filter(s=>view(old,s)!==view(next,s)).map(s=>groups[s])
}
