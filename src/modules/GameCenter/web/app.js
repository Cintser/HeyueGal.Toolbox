export function mountGameCenter({ $, call, node, notice, run, bind, button, pages, messages, scrollTop, panels }) {
  const navigation=panels(visible=>{
    const scanning=visible.includes('scan'), backups=visible.includes('backups');
    $('candidates').hidden=!scanning;
    $('manual').hidden=scanning;
    $('library').hidden=scanning||backups;
    $('libraryTools').hidden=$('scan').hidden=backups;
    $('patches').hidden=!backups;
    if(backups && archived!==visible.includes('archive')){
      archived=!archived;$('patchSearch').value='';renderPatches(true);
    }
    $('patchFiles').hidden=!visible.includes('files');
    if(!$('patchFiles').hidden)$('patchFiles').scrollIntoView({block:'start'});
    else scrollTop();
  },()=>{
    if($('editor').open||$('decision').open)return true;
    if($('patches').hidden||!['patchName','patchVersion','patchNote'].some(key=>$(key).value))return false;
    notice('备份信息尚未使用。请先备份或清空名称、版本和备注，再用侧键切换。',true);
    return true;
  });
  const states={planned:'想玩',playing:'在玩',completed:'已通关',paused:'搁置',dropped:'弃玩'};
  for(const [key,value] of Object.entries(states))for(const field of ['status','progress'])$(field).add(new Option(value,key));
  let offset=0,selected,filter={};
  const limit=30;
  const splitTags=text=>text.split(/[,，]/).map(x=>x.trim()).filter(Boolean);
  function info(game,extra){
    const box=node('div','','grow');box.append(node('p',game.name),node('small',extra||game.executable));return box;
  }
  function edit(game){
    selected=game;
    $('editPath').textContent=game.executable;
    $('manageHint').textContent='';
    for(const key of ['name','developer','notes'])$(key).value=game[key];
    for(const key of ['favorite','hidden'])$(key).checked=game[key];
    $('progress').value=game.status;$('tags').value=game.tags.join('，');$('editor').showModal();
  }
  Object.assign(messages,{
    already_removed:'此目录的游戏已移出。请在「已移出」中恢复原记录，保留原有资料和备份。',
    folder_in_use:'此目录已有游戏。要更换启动程序，请点该游戏的铅笔，再选「重新定位启动程序」。',
    invalid_launcher:'请选择本地游戏的 .exe 启动程序。'
  });
  let pendingAction=null;
  function confirmAction(title,body,hint,action,execute){
    $('decisionTitle').textContent=title;$('decisionBody').textContent=body;
    $('decisionHint').textContent=hint;$('accept').textContent=action;
    pendingAction=execute;$('decision').showModal();
  }
  $('decision').oncancel=()=>{pendingAction=null;};
  $('decline').onclick=()=>{pendingAction=null;$('decision').close();};
  bind('accept',async()=>{
    const action=pendingAction;pendingAction=null;$('decision').close();
    if($('editor').open)$('editor').close();
    if(action)await action();
  });
  async function showGroup(group){
    $('filters').reset();$('group').value=group;
    filter=group==='removed'?{removed:true}:{hidden:group==='hidden'};
    await load();scrollTop();
  }
  const identity=game=>({gameId:game.id,revision:game.revision});
  async function chooseLauncher(game){
    let choice;
    try{choice=await call('library.pick');}
    catch(e){if(game){$('manageHint').textContent=e.message;return;}throw e;}
    const title=game?'重新定位启动程序':'添加游戏';
    const detail=game?`${game.name}\n原位置：${game.executable}\n新位置：${choice.executable}`:`${choice.name}\n${choice.executable}`;
    const hint=(choice.warning?'文件名或目录像工具、安装包或补丁，请仔细核对。':'')+(game?'保留资料、补丁和存档备份。换目录后需重新确认存档位置。':'仅添加到游戏库，不运行或修改这个文件。');
    confirmAction(title,detail,hint,game?'确认更换':'加入游戏库',async()=>{
      const result=await call('library.attach',{candidate:choice.candidate,...(game?identity(game):{})});
      if(game)await load(offset);else await showGroup('all');
      notice((game?'启动程序已更新：':'已添加：')+result.game.name+(result.resetSource?'。请打开「存档」核对新位置。':''));
    });
  }
  function unchangedEditor(){
    const clean=['name','developer','notes'].every(k=>$(k).value===selected[k]) && ['favorite','hidden'].every(k=>$(k).checked===selected[k]) && $('progress').value===selected.status && $('tags').value===selected.tags.join('，');
    $('manageHint').textContent=clean?'':'请先保存已修改的资料，再执行此操作。';return clean;
  }
  bind('manual',()=>chooseLauncher(null));
  bind('relocate',()=>unchangedEditor()&&chooseLauncher(selected));
  bind('removeGame',()=>{
    if(!unchangedEditor())return;
    const game=selected;
    confirmAction('移出游戏库？',game.name+'\n'+game.executable,'只移出库记录，不删除游戏、存档、补丁或资料。可在「已移出」中恢复。','确认移出',async()=>{
      await call('library.remove',identity(game));await load(offset);
      notice('已移出：'+game.name+'。在「已移出」中可恢复。');
    });
  });
  async function restoreGame(game){
    await call('library.restore',identity(game));await showGroup(game.hidden?'hidden':'all');
    notice('已恢复：'+game.name+(game.hidden?'（保留原隐藏状态）':''));
  }
  const icons={
    launch:'M6 4.5v15L19 12z',
    folder:'M3 7V5a2 2 0 0 1 2-2h5l3 3h6a2 2 0 0 1 2 2v2M2 10h20l-2 9a2 2 0 0 1-2 1.5H6A2 2 0 0 1 4 19z',
    star:'M12 2.5l2.98 6.1 6.72.98-4.86 4.74 1.15 6.7L12 17.86 6.01 21l1.15-6.7L2.3 9.58l6.72-.98z',
    edit:'M15.5 5.5l3 3M4 20l4.2-1L21 6.2a1.6 1.6 0 0 0 0-2.3l-.9-.9a1.6 1.6 0 0 0-2.3 0L5 15.8z'
  };
  function iconButton(icon,label,fn,text=''){
    const b=button(text,fn),ns='http://www.w3.org/2000/svg';
    b.className=icon+' '+(text?'primary':'icon-btn');b.title=label;b.setAttribute('aria-label',label);
    const svg=document.createElementNS(ns,'svg'),path=document.createElementNS(ns,'path');
    for(const [key,value] of Object.entries({viewBox:'0 0 24 24','aria-hidden':'true',width:'17',height:'17',fill:icon==='launch'?'currentColor':'none',stroke:'currentColor','stroke-width':'1.8','stroke-linejoin':'round','stroke-linecap':'round'}))svg.setAttribute(key,value);
    path.setAttribute('d',icons[icon]);svg.append(path);b.prepend(svg);return b;
  }
  function gameActions(game,available){
    const actions=node('div','','game-actions');
    const target={gameId:game.id,revision:game.revision};
    const launch=iconButton('launch','启动游戏',async()=>{
      await call('library.launch',target);notice('已发送启动请求：'+game.name);
    },'启动游戏');
    launch.disabled=!available;
    if(!available)launch.title='未找到启动程序，请重新扫描并更换启动项';
    const folder=iconButton('folder','打开文件位置',()=>call('library.reveal',target));
    const star=iconButton('star',game.favorite?'取消收藏':'收藏',()=>update(game,{favorite:!game.favorite}));
    star.setAttribute('aria-pressed',String(game.favorite));
    actions.append(launch,folder,node('span',available?states[game.status]:'路径失效',available?'badge':'issue'),
      button('补丁',()=>openBackups(game,'patch')),button('存档',()=>openBackups(game,'save')),star,iconButton('edit','编辑游戏资料',()=>edit(game)));
    return actions;
  }
  async function load(start=0){
    const result=await call('library.query',{...filter,offset:start,limit});
    if(!result.items.length&&start>0)return load(Math.max(0,start-limit));
    // A refreshed list can invalidate a previously hidden game or scan result.
    if(!$('library').hidden)navigation.reset();
    offset=start;
    $('stats').textContent=`共 ${result.total} 款　收藏 ${result.favorites}　隐藏 ${result.hidden}　路径失效 ${result.missing}`+(result.removed?`　已移出 ${result.removed}`:'');
    $('rows').replaceChildren();
    for(const {game,available} of result.items){
      const row=node('div','','item');
      const detail=info(game,[game.developer,...game.tags].filter(Boolean).join(' · '));
      if(game.tags.length||game.developer)detail.append(node('small',game.executable));
      row.classList.add('game-row');
      detail.lastChild.classList.add('path');
      row.append(detail,game.removed?button('恢复入库',()=>restoreGame(game)):gameActions(game,available));
      $('rows').append(row);
    }
    if(!result.items.length)$('rows').append(node('div',filter.removed?'没有符合条件的已移出记录。':result.total?'没有符合条件的游戏。':result.removed?'当前游戏库为空，可在「已移出」中恢复游戏。':'可直接添加启动程序，或扫描目录后确认入库。不会运行程序或改动游戏文件。','empty'));
    pages(offset,result.matched,limit);
  }
  async function update(game,changes){
    await call('library.update',{id:game.id,revision:game.revision,changes});await load(offset);notice('资料已保存。');
  }
  $('filters').onsubmit=e=>{e.preventDefault();run(async()=>{
    const group=$('group').value;
    filter={keyword:$('keyword').value,tags:splitTags($('tag').value),hidden:group==='hidden'};
    if(group==='removed')filter.removed=true;
    if($('status').value)filter.status=$('status').value;
    if(group==='favorite')filter.favorite=true;
    if(group==='missing')filter.available=false;
    await load();
  });};
  $('details').onsubmit=e=>{e.preventDefault();run(async()=>{
    const changes={name:$('name').value,developer:$('developer').value,notes:$('notes').value,status:$('progress').value,tags:splitTags($('tags').value),favorite:$('favorite').checked,hidden:$('hidden').checked};
    $('editor').close();await update(selected,changes);
  });};
  $('cancel').onclick=()=>$('editor').close();
  bind('prev',()=>load(offset-limit));bind('next',()=>load(offset+limit));
  function scanRow(group){
    const row=node('div','','item');
    const folder=group.executable.slice(0,group.executable.lastIndexOf('\\'));
    const detail=info(group,folder);
    const select=node('select','');
    select.setAttribute('aria-label',group.name+'的启动程序');
    const choices=group.choices;
    let current=group.existing;
    const same=(a,b)=>a.toLowerCase()===b.toLowerCase();
    for(const x of choices)select.add(new Option(x.file+(x.chineseHint?' · 疑似简中':''),x.id));
    const missing=current&&!choices.some(x=>same(x.file,current.file));
    if(missing || (!current && choices.length>1 && choices.filter(x=>x.chineseHint).length!==1)){
      select.add(new Option('请选择启动程序',''),0);select.selectedIndex=0;
    }
    const hint=node('small','');
    const apply=button('',async()=>{
      if(current?.removed){
        const restored=await call('library.restore',identity(current));
        current={id:restored.game.id,revision:restored.game.revision,file:current.file};
        render();await load();notice('已恢复原记录，启动程序未改变。');return;
      }
      const candidate=select.value;
      const data=current ? await call('library.update',{id:current.id,revision:current.revision,changes:{candidate}}) : await call('library.add',{candidate});
      const file=data.game.executable.split('\\').pop();
      current={id:data.game.id,revision:data.game.revision,file};
      render();
      if(data.added)apply.textContent='已加入';
      await load();
    });
    function render(){
      const selected=choices.find(x=>x.id===select.value);
      if(current?.removed){apply.disabled=false;apply.textContent='恢复入库';hint.textContent='已移出 · 恢复原记录和备份关联，保留原启动项 '+current.file;return;}
      const unchanged=selected && current && same(selected.file,current.file);
      apply.disabled=group.conflict || !selected || !!unchanged;
      apply.textContent=group.conflict?'需核对':unchanged?'已在库中':current?'更换启动程序':'加入游戏库';
      hint.textContent=group.conflict?'此目录已有多条记录，未自动合并。':current?`库中：${current.file}${unchanged?'':' · 更换将保留资料和补丁'}`:choices.length>1?`${choices.length} 个启动项 · 请核对后再加入`:'';
    }
    select.onchange=render;render();
    if(choices.length===1 && !missing)detail.append(node('small',select.options[0].textContent));
    else detail.append(select);
    detail.append(hint);row.append(detail,apply);return row;
  }
  bind('scan',async()=>{
    const result=await call('library.scan');
    if(!result.excluded)throw new Error('游戏库模块版本过旧，请更新后重新扫描。');
    const {candidates,excluded,omitted,skipped,truncated}=result;
    const count=candidates.reduce((n,g)=>n+g.choices.length,0);
    $('found').textContent=`找到 ${candidates.length} 个候选目录 · ${count} 个启动项`;
    $('scanSummary').textContent=`按目录分组，不会运行程序。${skipped?'跳过 '+skipped+' 项。':''}${truncated?'已到扫描上限，请缩小范围重扫。':''}`;
    $('choices').replaceChildren(...candidates.map(scanRow));
    if(!candidates.length)$('choices').append(node('div','没有发现可选的游戏启动程序。请尝试选择游戏安装目录。','empty'));
    $('otherFiles').open=false;$('otherFiles').hidden=!excluded.length;
    $('otherTitle').textContent=`疑似补丁和工具 · ${excluded.length+omitted} 项${omitted?'（仅显示前 '+excluded.length+' 项）':''}`;
    $('excluded').replaceChildren(...excluded.map(x=>{
      const item=node('div','','item');
      item.append(node('span',x.reason==='archive'?'附属目录':'工具或安装包','badge'),node('div',x.executable,'grow'));return item;
    }));
    navigation.reset();navigation.enter('scan');
    $('manual').hidden=true;$('library').hidden=true;$('candidates').hidden=false;scrollTop();
  });
  bind('done',async()=>{navigation.reset();$('manual').hidden=false;$('candidates').hidden=true;$('library').hidden=false;await showGroup('all');});
  Object.assign(messages,{patch_limit:'单次备份上限为 2 万个文件、16 GiB。',patch_damaged:'备份文件缺失或内容有变化，已停止操作。',patch_write_failed:'不能新建目录，请检查可用空间和写入权限。',patch_conflict:'发现重名文件或目录，未覆盖现有内容。',operation_failed:'操作未完成，请检查文件是否存在、是否被占用以及可用空间。'});
  Object.assign(messages,{folder_missing:'找不到游戏目录，请检查磁盘和安装位置。',launch_failed:'无法打开，请检查所选启动程序及运行环境。',requires_admin:'该程序要求管理员权限，请从文件位置手动启动。',unknown_game:'游戏记录已变更，请重新打开游戏库。',wrong_folder:'请选择同一游戏目录中的启动程序。',patch_overlap:'不要选择整个游戏目录、游戏主程序或备份库。',empty_patch:'这个文件夹中没有可备份的文件。',invalid_patch_path:'备份路径无效，请检查文件名和目录层级。',unknown_patch:'未找到这份备份，请重新打开列表。',invalid_label:'请检查名称、版本号或备注。'});
  let patchGame,patchData,archived=false,inspected,fileOffset=0,kind='patch',kindName='补丁';
  function bytes(n){
    const units=['B','KiB','MiB','GiB'];let i=0;
    while(n>=1024&&i<3){i++;n/=1024;}
    return (i?n.toFixed(1):n)+' '+units[i];
  }
  function backupCall(action,params={}){return call(kind+'.'+action,{gameId:patchGame.id,...params});}
  function renderPatches(replay=false){
    if(replay!==true)navigation.close('files');
    $('patchFiles').hidden=true;
    const q=$('patchSearch').value.trim().toLowerCase();
    const items=patchData.items;
    const active=items.filter(x=>!x.archived).length;
    $('patchStats').textContent=`备份 ${active} 份 · 已归档 ${items.length-active} 份 · 合计 ${bytes(items.reduce((n,x)=>n+x.size,0))}`;
    $('patchHeading').textContent=archived?'已归档的'+kindName:kindName+'备份';
    $('patchHistory').textContent=archived?'返回备份':'已归档';
    const rows=$('patchRows');rows.replaceChildren();
    if(patchData.damaged.length)rows.append(node('div',`有 ${patchData.damaged.length} 份备份清单损坏，已隔离显示：${patchData.damaged.map(x=>x.slice(0,8)).join('、')}`,'item issue'));
    const list=items.filter(x=>x.archived===archived&&[x.name,x.version,x.note].some(v=>v.toLowerCase().includes(q)));
    for(const x of list){
      const row=node('div','','item');row.style.flexWrap='wrap';
      const title=node('div','','grow');title.style.minWidth='min(240px,100%)';
      title.append(node('p',x.name+(x.version?'　'+x.version:'')),node('small',`${new Date(x.created).toLocaleString('zh-CN',{hour12:false})} · ${x.count} 个文件 · ${bytes(x.size)} · ${x.patchId.slice(0,8)}`));
      if(x.note)title.append(node('small',x.note));
      const patchId=x.patchId;
      row.append(title,button('清单',()=>inspect(x,0)),button('校验',async()=>{
        notice(`正在逐个校验${kindName}文件…`);const r=await backupCall('verify',{patchId});notice(`${x.name}：${r.count} 个文件校验通过。`);
      }),button('恢复到…',async()=>{
        notice('请选择恢复位置，校验完成后会新建一个目录。');const r=await backupCall('restore',{patchId});notice(`已恢复 ${r.count} 个文件：${r.directory}`);
      }),button(archived?'取消归档':'归档',async()=>{
        await backupCall('archive',{patchId,archived:!archived});await refreshPatches();notice(archived?`已移回${kindName}备份。`:'已归档，备份文件仍保留。');
      }));rows.append(row);
    }
    if(!list.length)rows.append(node('div',q?`没有匹配的${kindName}。`:archived?`还没有归档的${kindName}。`:kind==='save'?'尚无存档备份。上方是游戏原存档，下方只列出工具箱保存的历史版本。':'尚无补丁。可备份单个文件或整个补丁文件夹。','empty'));
  }
  async function refreshPatches(){patchData=await backupCall('list');renderPatches();}
  let includeSystem=false;
  messages.save_changed='存档内容或位置有变化。请退出游戏，点「重新查找」后再备份。';
  async function discoverSaves(){
    const picker=$('saveChoice'), hint=$('saveHint');
    picker.replaceChildren();$('sourcePicker').hidden=true;$('saveNow').disabled=true;
    $('sourcePath').textContent=$('sourceMeta').textContent='';$('saveForget').hidden=true;
    hint.textContent='正在查找这款游戏的存档位置…';
    try{
      const result=await backupCall('discover',{system:includeSystem});
      const items=result.items, usable=items.filter(x=>x.count>0), pinned=usable.find(x=>x.remembered);
      $('saveForget').hidden=!result.pinned&&!result.invalid;
      const notes=[];
      if(result.invalid)notes.push('之前记住的位置已失效：'+(result.pinned||'无法读取')+'。');
      if(result.missing)notes.push('找不到游戏安装目录。');
      if(!items.length)notes.push('未找到匹配位置。请在游戏里存一次档并退出，再点「重新查找」。');
      else if(!usable.length)notes.push('找到的文件夹还是空的。请先在游戏里存档并退出，再点「重新查找」。');
      else if(!pinned)notes.push(usable.length>1?'找到多个可能的位置，请根据刚才存档的时间选择。':'找到一个可能的位置，请核对路径和修改时间。');
      if(!includeSystem&&!pinned)notes.push('也可点「查找系统目录」，按游戏名检查文档、Saved Games 和 AppData。');
      if(includeSystem)notes.push('已按游戏名查找常用系统位置。');
      if(result.partial)notes.push('部分位置无法检查或达到上限，可手动选择。');
      hint.textContent=notes.join('');
      if(!items.length)return;
      $('sourcePicker').hidden=false;
      const initial=pinned||(!result.invalid&&usable.length===1?usable[0]:null);
      if(!initial)picker.add(new Option(usable.length?'请选择存档位置':'尚无可备份文件',''));
      for(const x of items){
        const date=x.modified?new Date(x.modified).toLocaleString('zh-CN',{hour12:false}):'空文件夹';
        const option=new Option(`${x.remembered?'已记住 · ':''}${date} · ${x.path}`,x.id);
        option.disabled=!x.count;picker.add(option);
      }
      picker.value=initial?.id||'';
      picker.onchange=()=>{
        const x=items.find(e=>e.id===picker.value);
        $('saveNow').disabled=!x?.count;
        $('sourcePath').textContent=x?.path||(!usable.length?items.map(e=>e.path).join(' · '):'');
        $('sourceMeta').textContent=x?`${x.reason} · ${x.count} 个文件 · ${bytes(x.size)} · 最近修改 ${new Date(x.modified).toLocaleString('zh-CN',{hour12:false})}${x.folder?' · 将备份整个文件夹':''}${!x.hasSaveFiles&&!x.remembered?' · 未识别到常见存档格式，请核对':''}`:'';
      };
      picker.onchange();
    }catch(e){hint.textContent='自动查找未完成：'+e.message+' 仍可手动备份。';}
  }
  bind('saveAgain',discoverSaves);
  bind('saveSystem',async()=>{includeSystem=true;await discoverSaves();});
  bind('saveForget',async()=>{await backupCall('forget');await discoverSaves();notice('已忘记位置，原存档和备份均保留。');});
  bind('saveNow',()=>backup('backup'));
  async function openBackups(game,type){
    navigation.reset();
    patchGame=game;archived=false;kind=type;kindName=kind==='save'?'存档':'补丁';
    for(const key of ['patchName','patchVersion','patchNote','patchSearch'])$(key).value='';
    $('patchName').placeholder=kindName+'名（默认用文件名）';
    $('patchName').setAttribute('aria-label',kindName+'名称');
    $('patchSearch').setAttribute('aria-label','搜索'+kindName);
    $('patchNote').placeholder=kind==='save'?'备注，例如路线、章节或选项':'备注，例如适用的游戏版本';
    $('patchNote').setAttribute('aria-label',kindName+'备注');
    const isSave=kind==='save';includeSystem=false;
    $('saveSources').hidden=$('rememberLabel').hidden=!isSave;$('rememberSource').checked=true;
    $('patchFile').classList.toggle('primary',!isSave);
    $('patchFile').textContent=isSave?'手选文件备份':'备份文件';$('patchFolder').textContent=isSave?'手选文件夹备份':'备份文件夹';
    $('backupTip').textContent=isSave?'备份前请退出游戏。「恢复到…」仅提取到新目录，不覆盖游戏进度。':'每次新建一个版本。恢复到新目录，不覆盖游戏，也不运行补丁。';
    $('fileRows').replaceChildren();$('fileTitle').textContent='';inspected=null;
    await refreshPatches();
    $('patchTitle').textContent=game.name+' · '+kindName+'管理';$('patchTitle').style.overflowWrap='anywhere';
    navigation.enter('backups');
    $('libraryTools').hidden=$('scan').hidden=true;$('library').hidden=true;$('patches').hidden=false;scrollTop();
    if(isSave)await discoverSaves();
  }
  async function backup(action){
    notice(action==='backup'?'正在备份所选存档…':`请选择${kindName}，备份期间请勿关闭游戏库。`);
    const params={name:$('patchName').value,version:$('patchVersion').value,note:$('patchNote').value};
    if(kind==='save')params.remember=$('rememberSource').checked;
    if(action==='backup')params.candidate=$('saveChoice').value;
    const result=await backupCall(action,params);
    archived=false;navigation.close('archive');
    for(const key of ['patchName','patchVersion','patchNote','patchSearch'])$(key).value='';
    await refreshPatches();
    if(kind==='save')await discoverSaves();
    notice(`已备份 ${result.name}，共 ${result.count} 个文件。`+(result.rememberFailed?'本次未能记住位置。':''));
  }
  async function inspect(x,start){
    const data=await backupCall('inspect',{patchId:x.patchId,offset:start});
    inspected=x;fileOffset=start;$('fileTitle').textContent=[x.name,x.version,'文件清单'].filter(Boolean).join(' · ');
    $('fileRows').replaceChildren();
    for(const file of data.files){const row=node('div','','item');const text=node('div',file.path,'grow');text.title='SHA-256: '+file.hash;row.append(text,node('small',bytes(file.size)));$('fileRows').append(row);}
    $('fileRange').textContent=`${start+1}–${start+data.files.length} / ${data.count}`;$('filePrev').disabled=!start;$('fileNext').disabled=start+data.files.length>=data.count;
    navigation.enter('files');
    $('patchFiles').hidden=false;$('patchFiles').scrollIntoView({block:'start'});
  }
  bind('patchBack',()=>{navigation.reset();$('patches').hidden=true;$('libraryTools').hidden=$('scan').hidden=false;$('library').hidden=false;});
  bind('patchHistory',()=>{
    archived=!archived;$('patchSearch').value='';renderPatches();
    if(archived)navigation.enter('archive');else navigation.close('archive');
  });
  $('patchSearch').oninput=()=>renderPatches();
  bind('patchFile',()=>backup('importFile'));bind('patchFolder',()=>backup('importFolder'));
  bind('filePrev',()=>inspect(inspected,fileOffset-50));bind('fileNext',()=>inspect(inspected,fileOffset+50));bind('hideFiles',()=>{navigation.close('files');$('patchFiles').hidden=true;});
  run(()=>load());
  return navigation;
}
