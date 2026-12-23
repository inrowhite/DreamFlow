import { ref } from 'vue'
import { HubConnectionBuilder, HttpTransportType, LogLevel } from '@microsoft/signalr'

export const connected = ref(false)
export const directory = ref('')
export const problem = ref('')
export const changes = new HubConnectionBuilder()
  .withUrl('/changes', { transport: HttpTransportType.LongPolling })
  .configureLogging(LogLevel.None).withAutomaticReconnect().build()

export async function api(path: string, body?: unknown) {
  const response = await fetch('/api/' + path, body === undefined ? {} : {
    method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body)
  })
  const result = await response.json()
  if (!response.ok) throw Object.assign(new Error(result.error || '操作失败，请重试'), {code:result.code})
  return result
}

changes.onreconnecting(() => connected.value = false)
changes.onclose(() => connected.value = false)
changes.onreconnected(() => { connected.value = true })

export async function connect() {
  try {
    directory.value = (await api('status')).directory
    await changes.start()
    connected.value = true
    problem.value = ''
  } catch {
    problem.value = '本机服务连接失败，请重新打开应用。'
  }
}
