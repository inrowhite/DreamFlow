import { computed, ref } from 'vue'
import { HubConnectionBuilder, HubConnectionState, HttpTransportType, LogLevel } from '@microsoft/signalr'

export const connection = ref<'connecting'|'connected'|'reconnecting'|'disconnected'>('disconnected')
export const connected = computed(() => connection.value === 'connected')
export const directory = ref('')
export const problem = ref('')
export const changes = new HubConnectionBuilder()
  .withUrl('/changes', { transport: HttpTransportType.LongPolling })
  .configureLogging(LogLevel.None).withAutomaticReconnect().build()

export async function api(path: string, body?: unknown, signal?: AbortSignal) {
  const response = await fetch('/api/' + path, body === undefined ? (signal ? {signal} : {}) : {
    ...(signal ? {signal} : {}), method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body)
  })
  const result = await response.json()
  if (!response.ok) {
    const valid = typeof result?.error === 'string' && result.error.trim()
    throw Object.assign(new Error(valid ? result.error : '操作失败，请重试'), {code:valid ? result.code : undefined,status:response.status})
  }
  return result
}

changes.onreconnecting(() => connection.value = 'reconnecting')
changes.onclose(() => connection.value = 'disconnected')
changes.onreconnected(() => connection.value = 'connected')

let starting:Promise<void>|undefined
export function connect() {
  if (starting) return starting
  if (changes.state !== HubConnectionState.Disconnected) return Promise.resolve()
  connection.value = 'connecting'
  starting = start().finally(() => starting = undefined)
  return starting
}
async function start() {
  try {
    directory.value = (await api('status')).directory
    await changes.start()
    if (changes.state === HubConnectionState.Connected) connection.value = 'connected'
    if (problem.value === failure) problem.value = ''
  } catch {
    connection.value = 'disconnected'
    problem.value = failure
  }
}
const failure = '本机服务连接失败，请重试。'
