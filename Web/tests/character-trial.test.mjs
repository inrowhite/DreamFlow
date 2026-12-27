import {test} from 'node:test'
import assert from 'node:assert/strict'
import {readFileSync} from 'node:fs'
import {setImmediate as settle} from 'node:timers/promises'
import {compileScript,parse} from 'vue/compiler-sfc'
import * as vue from 'vue'
import ts from 'typescript'

// 执行真实组件 setup。仅替换网络、窗口和弹层宿主，写入是否落地与回包时机分别控制。
const source=readFileSync(new URL('../CharacterTrial.vue',import.meta.url),'utf8')
const script=compileScript(parse(source).descriptor,{id:'trial'}).content
const {outputText}=ts.transpileModule(script,{compilerOptions:{module:ts.ModuleKind.CommonJS,target:ts.ScriptTarget.ES2022}})
const run=new Function('require','exports','window','clearTimeout',outputText)
const defer=()=>Promise.withResolvers()
const next=async()=>{await vue.nextTick();await settle()}
const key=k=>[k.card,k.revision,k.online].join('/')
async function site(clock={setTimeout:()=>0,clearTimeout}){
  let unmount
  const connected=vue.ref(true),calls=[],saved=new Map(),fail={}
  const props=vue.reactive({card:'a',revision:'1',number:1,loading:false})
  const store=k=>{
    const id=key(k)
    if(!saved.has(id))saved.set(id,{draft:'',version:0,expires:new Date(Date.now()+86400000).toISOString(),parts:[],available:[],models:[]})
    return saved.get(id)
  }
  const current=()=>store({...props,online:false})
  async function api(path,data){
    const op=path.split('/').at(-1),cmd=JSON.parse(JSON.stringify(data))
    calls.push({op,cmd})
    const s=store(cmd.key??cmd.input.key)
    const commit=()=>{
      if(op==='page')return structuredClone(s)
      if(op==='input'){
        if(cmd.version!==s.version)throw Object.assign(new Error('版本冲突'),{status:400})
        s.draft=cmd.text
        return ++s.version
      }
      if(op==='preview'){
        assert.equal(cmd.input.version,s.version)
        assert.equal(cmd.input.text,s.draft)
        return {id:crypto.randomUUID(),quote:{needsConfirmation:false},expires:new Date(Date.now()+300000).toISOString()}
      }
      if(op==='send'){
        s.parts.push({operation:cmd.preview,state:'complete',text:s.draft,reply:'答',charge:'settled'})
        s.draft='';s.version++
        return true
      }
      throw Error(op)
    }
    return fail[op]?fail[op](commit,s,cmd):commit()
  }
  const modules={vue:{...vue,onBeforeUnmount(fn){unmount=fn}},'./service':{connected,api}}
  const exports={}
  run(k=>modules[k]??{},exports,clock,clock.clearTimeout)
  const ui=exports.default.setup(props,{emit(){},expose(){}})
  ui.dialog.value={open:false,showModal(){this.open=true},close(){this.open=false}}
  ui.opened()
  await next()
  const type=t=>{ui.text.value=t;ui.edit()}
  const count=op=>calls.filter(c=>c.op===op).length
  const reconnect=async()=>{connected.value=false;await next();connected.value=true;await next()}
  return {ui,props,connected,fail,count,type,reconnect,current,calls,unmount}
}
function lose(commit){commit();throw new TypeError('lost')}
test('试聊正常保存，关闭重开取回原稿',async()=>{
  const {ui,type,count}=await site()
  type('甲');await ui.save()
  assert.equal(ui.page.value.version,1)
  ui.close();await next();ui.opened();await next()
  assert.equal(ui.text.value,'甲');assert.equal(count('input'),1)
})
for(const action of ['重连','预览','切换','关闭']){
  test('试聊保存成功但响应丢失后直接'+action+'，核对不重复写入',async()=>{
    const {ui,type,fail,count,current,reconnect}=await site()
    fail.input=lose
    type('甲');await ui.save().catch(()=>{})
    delete fail.input
    assert.equal(current().version,1)
    if(action==='重连'){await reconnect();assert.equal(ui.page.value.version,1)}
    if(action==='预览'){ui.prepare();await next();assert.ok(ui.preview.value)}
    if(action==='切换'){ui.switchTo(true);await next();assert.equal(ui.online.value,true)}
    if(action==='关闭'){ui.close();await next();assert.equal(ui.dialog.value.open,false)}
    assert.equal(count('input'),1);assert.equal(count('send'),0)
  })
}
for(const status of [0,400]){
  test(status?'试聊写入失败后明确重试':'试聊草稿未到达后端，重查后保留当前输入',async()=>{
    const {ui,type,fail,count,current}=await site()
    fail.input=()=>{throw Object.assign(Error('未提交'),{status})}
    type('未发');await ui.save().catch(()=>{})
    assert.equal(current().version,0);assert.equal(ui.text.value,'未发')
    delete fail.input
    ui.prepare();await next()
    assert.ok(ui.preview.value);assert.equal(current().draft,'未发');assert.equal(count('send'),0)
  })
}
for(const lost of [false,true]){
  test('重连早于保存回包，后续输入优先，丢包='+lost,async()=>{
    const {ui,type,fail,reconnect,current,count}=await site()
    const wait=defer()
    fail.input=async commit=>{delete fail.input;const v=commit();await wait.promise;if(lost)throw Error('丢失');return v}
    type('旧');const saving=ui.save().catch(()=>{})
    type('更新');await reconnect()
    assert.equal(ui.text.value,'更新')
    wait.resolve();await saving;await next()
    ui.prepare();await next()
    assert.equal(ui.text.value,'更新');assert.equal(current().draft,'更新')
    assert.ok(ui.preview.value);assert.equal(current().version,2);assert.equal(count('input'),2)
  })
}
test('他处已推进版本时保留两稿，不盲目覆盖',async()=>{
  const {ui,type,current,count}=await site()
  type('本地');Object.assign(current(),{draft:'别处',version:2})
  await ui.save().catch(()=>{});ui.prepare();await next()
  assert.equal(ui.text.value,'本地');assert.equal(current().draft,'别处');assert.equal(count('preview'),0)
  assert.equal(ui.conflict.value.draft,'别处')
  ui.resolveConflict(true);await next()
  assert.equal(current().draft,'本地');assert.equal(current().version,3)
})
test('旧页面回包不能覆盖重开或改模式后的内容',async()=>{
  const {ui,fail,type}=await site()
  const wait=defer()
  fail.page=async commit=>{delete fail.page;const old=commit();await wait.promise;return old}
  const late=ui.load(true)
  ui.close();await next();ui.opened();await next()
  ui.switchTo(true);await next()
  type('在线');await ui.save()
  wait.resolve();await late
  assert.equal(ui.online.value,true);assert.equal(ui.text.value,'在线')
  ui.switchTo(false);await next();assert.equal(ui.text.value,'')
})
test('同一弹层页面逆序不覆盖后来输入',async()=>{
  const {ui,fail,type}=await site()
  const wait=defer()
  fail.page=async commit=>{delete fail.page;const old=commit();await wait.promise;return old}
  const late=ui.load(true)
  type('新输入');await ui.save();await ui.load()
  wait.resolve();await late
  assert.equal(ui.text.value,'新输入');assert.equal(ui.page.value.version,1)
})
for(const field of ['card','revision']){
  test('人物或稿件变化隔离旧保存回包 '+field,async()=>{
    const {ui,props,type,fail}=await site()
    const wait=defer()
    fail.input=async commit=>{delete fail.input;const v=commit();await wait.promise;return v}
    type('旧稿');const saving=ui.save().catch(()=>{})
    props[field]='2';await next();ui.opened();await next()
    type('另一稿');const other=ui.save()
    wait.resolve();await Promise.all([saving,other]);await next()
    assert.equal(ui.text.value,'另一稿');assert.equal(ui.page.value.draft,'另一稿')
  })
}
for(const kind of ['成功','回滚','未知']){
  test('模型发送响应丢失，'+kind+'按原操作核对且不重发',async()=>{
    const {ui,type,fail,count,current}=await site()
    type('要发');ui.prepare();await next()
    const id=ui.preview.value.id
    fail.send=(commit,s)=>{
      if(kind==='成功')commit()
      if(kind==='回滚')s.rolledBack=id
      throw Error('网络中断')
    }
    ui.send();await next()
    for(let i=0;i<3;i++)await ui.load(true)
    if(kind==='成功'){
      assert.equal(ui.page.value.parts.length,1);assert.equal(ui.text.value,'')
      assert.equal(current().parts.filter(p=>p.charge==='settled').length,1)
    }else if(kind==='回滚'){
      assert.equal(ui.unknown.value,'');assert.equal(ui.text.value,'要发')
      ui.prepare();await next();assert.ok(ui.preview.value)
    }else{
      assert.equal(ui.unknown.value,id)
      ui.close();await next();assert.equal(ui.dialog.value.open,false)
      ui.opened();await next();assert.equal(ui.unknown.value,id)
    }
    assert.equal(count('send'),1);assert.equal(count('input'),1)
    assert.equal(current().parts.length,kind==='成功'?1:0)
  })
}

test('断线期间保存已落地，重连只读确认，不抹掉新输入',async()=>{
  const {ui,fail,connected,current,type,count}=await site()
  fail.input=commit=>{commit();connected.value=false;throw TypeError('断线')}
  type('已保存');await ui.save().catch(()=>{})
  type('尚未提交');delete fail.input;connected.value=true;await next()
  assert.equal(ui.page.value.version,1);assert.equal(ui.text.value,'尚未提交')
  assert.equal(count('input'),1)
  ui.close();await next()
  assert.equal(current().draft,'尚未提交');assert.equal(current().version,2)
})
test('核对时关闭再打开，旧页面不能解除未知发送或写回旧稿',async()=>{
  const {ui,type,fail,current,count}=await site()
  type('第一句');ui.prepare();await next()
  const id=ui.preview.value.id
  fail.send=()=>{throw TypeError('未知')}
  ui.send();await next()
  const wait=defer()
  fail.page=async commit=>{delete fail.page;const old=commit();await wait.promise;return old}
  const late=ui.load(true)
  ui.close();await next();ui.opened();await next()
  assert.equal(ui.unknown.value,id)
  current().rolledBack=id
  await ui.load(true)
  type('新文字');await ui.save()
  wait.resolve();await late
  assert.equal(ui.unknown.value,'');assert.equal(ui.text.value,'新文字')
  assert.equal(count('send'),1)
})
test('核对时只接受原操作回滚凭据，其他操作不能恢复发送',async()=>{
  const {ui,fail,count,type,current}=await site()
  type('问句');ui.prepare();await next()
  const id=ui.preview.value.id
  fail.send=()=>{throw Error('暂无回执')}
  ui.send();await next()
  current().rolledBack=crypto.randomUUID()
  await ui.load(true);ui.prepare();await next()
  assert.equal(ui.unknown.value,id);assert.equal(count('preview'),1);assert.equal(count('send'),1)
})
test('冲突后选择已保存稿，不另写版本',async()=>{
  const {ui,current,type,count}=await site()
  type('本地')
  Object.assign(current(),{version:1,draft:'已保存'})
  await ui.save().catch(()=>{})
  ui.resolveConflict(false)
  assert.equal(ui.text.value,'已保存')
  ui.close();await next()
  assert.equal(count('input'),1);assert.equal(current().version,1)
})

// 只调度组件注册的计时器，网络屏障由每个用例独立释放。
function clockwork(){
  let serial=0
  const jobs=new Map()
  return {
    setTimeout(fn,ms){jobs.set(++serial,{fn,ms});return serial},
    clearTimeout(id){jobs.delete(id)},
    polls:()=>[...jobs.values()].filter(j=>j.ms>=600&&j.ms<10000).length,
    async fire(ms){
      const job=[...jobs].find(([,j])=>ms==='expiry'?j.ms>80000000:j.ms===ms)
      assert.ok(job,'缺少定时器 '+ms)
      jobs.delete(job[0]);job[1].fn();await next()
    }
  }
}
async function generating(clock=clockwork()){
  const s=await site(clock)
  s.type('第一句');s.ui.prepare();await next()
  s.fail.send=(commit,data)=>{
    commit()
    Object.assign(data.parts[0],{state:'waiting',charge:'sent',reply:''})
    return true
  }
  s.ui.send();await next()
  assert.ok(s.ui.waiting.value)
  const data=s.current()
  const finish=()=>Object.assign(data.parts[0],{reply:'已完成',state:'complete',charge:'settled'})
  function check(text=''){
    assert.equal(s.ui.waiting.value,false)
    assert.equal(s.ui.last.value.reply,'已完成')
    assert.equal(s.ui.last.value.text,'第一句')
    assert.equal(s.ui.text.value,text)
    assert.equal(s.count('send'),1)
    assert.equal(data.parts.length,1)
    assert.equal(data.parts.filter(p=>p.charge==='settled').length,1)
    assert.equal(s.ui.page.value.version,data.version)
  }
  function hold(op){
    const barrier=defer()
    s.fail[op]=async commit=>{delete s.fail[op];const result=commit();await barrier.promise;return result}
    return async()=>{barrier.resolve();await next()}
  }
  return {...s,clock,finish,check,hold}
}
for(const lost of [false,true])for(const overlap of [false,true]){
  test('生成中输入，轮询重叠='+overlap+'，保存丢回包='+lost,async()=>{
    const {ui,clock,hold,type,fail,finish,check,count,current}=await generating()
    const release=hold('page')
    await clock.fire(600)
    if(!overlap)await release()
    if(lost)fail.input=lose
    type('下一句');await clock.fire(220)
    assert.equal(current().draft,'下一句');assert.equal(ui.page.value.version,3)
    finish()
    if(overlap)await release()
    await clock.fire(600)
    check('下一句')
    assert.equal(clock.polls(),0);assert.equal(count('input'),2)
    ui.prepare();await next();assert.ok(ui.preview.value);assert.equal(count('input'),2)
  })
}
test('轮询先于保存确认返回，生成完成时仍保留下条输入',async()=>{
  const {ui,clock,hold,type,finish,check}=await generating()
  const page=hold('page'),save=hold('input')
  await clock.fire(600);type('后续');await clock.fire(220)
  await page();finish();await clock.fire(600)
  assert.equal(ui.waiting.value,false);assert.equal(ui.text.value,'后续')
  assert.ok(ui.saving.value);await save();check('后续')
})
test('自动保存失败仍能看到回复，保留未保存输入且不反复写',async()=>{
  const {clock,hold,type,fail,finish,check,count}=await generating()
  const release=hold('page');await clock.fire(600)
  fail.input=()=>{throw Error('拒绝')}
  type('本地');await clock.fire(220)
  finish();await release();await clock.fire(600);check('本地')
  assert.equal(count('input'),2)
})
test('一次轮询在途时连续自动保存不创建并行轮询',async()=>{
  const {clock,hold,type,finish,check,count}=await generating()
  const release=hold('page');await clock.fire(600)
  for(let i=0;i<8;i++){type('输入'+i);await clock.fire(220);assert.equal(clock.polls(),0)}
  assert.equal(count('page'),3);assert.equal(count('input'),9)
  await release();assert.equal(clock.polls(),1)
  finish();await clock.fire(600);check('输入7')
  assert.equal(count('page'),4);assert.equal(clock.polls(),0)
})
test('旧等待状态晚于重连后完成结果，不回退也不重启轮询',async()=>{
  const {clock,hold,finish,check,reconnect}=await generating()
  const release=hold('page');await clock.fire(600)
  finish();await reconnect();check();await release();check()
  assert.equal(clock.polls(),0)
})
test('在途保存丢回执和断线重连交错，恢复草稿和任务',async()=>{
  const {clock,connected,fail,type,finish,check,count}=await generating()
  const block=defer()
  fail.input=async commit=>{commit();await block.promise;throw Error('断线')}
  type('下一句');await clock.fire(220)
  connected.value=false;await next();assert.equal(clock.polls(),0)
  connected.value=true;await next();block.resolve();await next()
  finish();await clock.fire(600);check('下一句');assert.equal(count('input'),2)
})
test('已完成后迟到的丢包核对页不能回退到等待状态',async()=>{
  const {clock,hold,type,fail,finish,check}=await generating()
  const release=hold('page');fail.input=lose
  type('新');await clock.fire(220);finish();await clock.fire(600)
  await release();check('新');assert.equal(clock.polls(),0)
})
for(const action of ['close','card','revision','mode','unmount','expiry']){
  test('轮询生命周期 '+action+' 后旧请求失效',async()=>{
    const {ui,clock,hold,props,unmount,finish,count,check}=await generating()
    const release=hold('page');await clock.fire(600)
    if(action==='close')ui.close()
    else if(action==='unmount')unmount()
    else if(action==='expiry')await clock.fire('expiry')
    else if(action==='mode')ui.switchTo(true)
    else props[action]='2'
    await next()
    const before=count('page')
    finish();await release()
    assert.equal(clock.polls(),0);assert.equal(count('page'),before)
    assert.equal(ui.last.value,undefined)
    if(action==='close'){ui.opened();await next();check()}
    if(action==='mode')assert.equal(ui.online.value,true)
  })
}
for(const stop of [false,true]){
  test('任务结束后停止轮询，主动停止='+stop,async()=>{
    const {ui,clock,fail,current,count}=await generating()
    const end=()=>Object.assign(current().parts[0],{state:'failed',charge:'pending'})
    if(stop){fail.stop=end;ui.stop();await next()}
    else{end();await clock.fire(600)}
    assert.equal(clock.polls(),0);assert.equal(ui.last.value.charge,'pending')
    assert.equal(count('send'),1);assert.equal(count('stop'),stop?1:0)
  })
}
test('实际定时器，自动保存与在途查询交错后同窗完成', {timeout:5000},async()=>{
  const {ui,hold,fail,type,finish,check}=await generating({setTimeout:(fn,ms)=>setTimeout(fn,ms).unref(),clearTimeout})
  const started=defer(),saved=defer(),done=defer()
  const release=hold('page'),read=fail.page
  fail.page=(...args)=>{started.resolve();return read(...args)}
  await started.promise
  fail.input=commit=>{const v=commit();saved.resolve();return v}
  type('真实计时');await saved.promise;await next()
  const unwatch=vue.watch(ui.waiting,value=>{if(!value)done.resolve()})
  finish();await release();await done.promise;unwatch()
  check('真实计时')
})

test('连续查询失败按上限退避，恢复后只收一条回复',async()=>{
  const {clock,fail,finish,check,count}=await generating()
  fail.page=()=>{throw TypeError('查询失败')}
  for(const delay of [600,1200,2400,4800]){
    await clock.fire(delay);assert.equal(clock.polls(),1)
  }
  delete fail.page;finish();await clock.fire(4800);check()
  assert.equal(count('page'),7);assert.equal(clock.polls(),0)
})
test('生成中草稿冲突，显示完成结果并保留两份文字供选择',async()=>{
  const {clock,current,type,finish,ui,count}=await generating()
  Object.assign(current(),{draft:'其他修改',version:3})
  type('当前稿');await clock.fire(220)
  finish();await clock.fire(600)
  assert.equal(ui.last.value.reply,'已完成')
  assert.equal(ui.text.value,'当前稿')
  assert.equal(ui.conflict.value.draft,'其他修改')
  ui.resolveConflict(true);await next()
  assert.equal(current().draft,'当前稿');assert.equal(current().version,4)
  assert.equal(ui.waiting.value,false);assert.equal(count('send'),1)
})
