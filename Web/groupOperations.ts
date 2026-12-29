import {reactive} from 'vue'
import type {GroupResponse,Rewrite} from './chat'

export type Revision={operationId:string;conversationId:string;target:Rewrite;candidate?:string;confirmation?:string}

// 仅在当前窗口存放已经提交、回执未明的操作。换群后仍可按原号查询，
// 不把预览、正文或批准写到浏览器存储，也不把待核对命令拿去重新发送。
export const responseChecks=reactive(new Map<string,GroupResponse>())
export const revisionChecks=reactive(new Map<string,Revision>())
