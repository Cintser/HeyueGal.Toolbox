export function mountTranslation({ $, call, node, notice, run, bind, button, pages, messages, scrollTop, panels }) {
  let draft,offset=0,search='',edits=new Map(),termDirty=false;
  const introSummary=$('summary').textContent;
  const navigation=panels(visible=>{
    $('intro').hidden=visible.includes('workspace');
    for(const id of ['workspace','glossary','results'])$(id).hidden=!visible.includes(id);
    if($('workspace').hidden)$('summary').textContent=introSummary;
    else summary();
    scrollTop();
  },()=>{
    if(!edits.size&&!termDirty)return false;
    notice('有未保存的译文或术语，请先保存再用侧键切换。',true);
    return true;
  });
  const limit=20;
  const names={untranslated:'未译',unchanged:'与原文相同',kana:'残留假名',controls:'控制符变化',terminology:'术语不符'};
  const request=(op,args={})=>call('text.'+op,{draftId:draft.draftId,...args});
  function summary(){
    $('summary').textContent=`${draft.source} · ${draft.encoding.toUpperCase()} · 已译 ${draft.translated}/${draft.count} · 第 ${draft.revision} 版${edits.size?' · '+edits.size+' 条未保存':''}`;
  }
  function clean(){if(edits.size||termDirty)throw new Error('请先保存本页译文和术语，再继续。');}
  function showResults(title){
    navigation.close('results');navigation.enter('results');
    const panel=$('results');panel.hidden=false;panel.replaceChildren(node('h2',title));return panel;
  }
  async function lookup(row){
    const data=await request('lookup',{original:row.original});
    const out=showResults(`第 ${row.line} 行 · ${data.ambiguous?'有多种译法，请自行选择':'已保存的译文与术语'}`);
    if(!data.alternatives.length&&!data.terms.length)out.append(node('p','当前脚本还没有匹配的译文或术语。','muted'));
    for(const text of data.alternatives)out.append(node('p',text));
    for(const term of data.terms)out.append(node('p',`${term.key} → ${term.value}`,'muted'));
    out.scrollIntoView({block:'nearest'});
  }
  async function page(start=0,query=search){
    clean();const result=await request('page',{offset:start,limit,...(query?{search:query}:{})});
    navigation.close('results');
    offset=start;search=query;$('rows').replaceChildren();$('results').hidden=true;
    for(const item of result.items){
      const row=node('div','','item');const original=node('div',item.original,'grow original');
      const input=node('input','');input.value=item.translation;input.placeholder='输入译文';input.maxLength=16384;input.setAttribute('aria-label','第 '+item.line+' 行译文');
      input.oninput=()=>{if(input.value===item.translation)edits.delete(item.line);else edits.set(item.line,input.value);summary();};
      const cell=node('div','','translation');cell.append(input);
      row.append(node('span',String(item.line),'line'),original,cell,button('查译法',()=>lookup(item)));$('rows').append(row);
    }
    if(!result.items.length)$('rows').append(node('div','没有匹配的句子。','empty'));
    pages(offset,result.matched,limit);summary();
  }
  bind('open',async()=>{
    clean();let next;
    try{next=await call('text.extract',{encoding:$('encoding').value});}
    catch(e){if(e.message!==messages.cancelled){navigation.reset();$('intro').hidden=false;$('workspace').hidden=true;draft=null;}throw e;}
    navigation.reset();navigation.enter('workspace');$('results').hidden=true;$('rows').replaceChildren();
    draft=next;$('intro').hidden=true;$('workspace').hidden=false;$('glossary').hidden=true;$('search').value='';await page(0,'');
    if(draft.revision)notice('已恢复上次保存的译文和术语。');
  });
  $('filters').onsubmit=e=>{e.preventDefault();run(()=>page(0,$('search').value.trim()));};
  bind('prev',()=>page(offset-limit));bind('next',()=>page(offset+limit));
  bind('save',async()=>{
    if(!edits.size){notice('本页没有待保存的译文。');return;}
    const data=await request('edit',{revision:draft.revision,edits:Array.from(edits,([line,translation])=>({line,translation}))});
    Object.assign(draft,data);edits.clear();
    if(termDirty){summary();notice('译文已保存，术语尚未保存。');return;}
    await page(search?0:offset);notice('译文已保存到本地。');
  });
  bind('terms',()=>{
    if(!$('glossary').hidden)return;
    navigation.enter('glossary');
    $('termsText').value=Object.entries(draft.terms).map(([a,b])=>a+'='+b).join('\n');$('glossary').hidden=false;
  });
  $('termsText').oninput=()=>termDirty=true;
  bind('discard',()=>{navigation.close('glossary');termDirty=false;$('glossary').hidden=true;});
  bind('store',async()=>{
    const terms=$('termsText').value.split('\n').filter(line=>line.trim()).map(line=>{
      const i=line.indexOf('=');if(i<1||!line.slice(i+1).trim())throw new Error('术语请使用 原词=译词 格式。');
      return {source:line.slice(0,i),target:line.slice(i+1)};
    });
    Object.assign(draft,await request('terms',{revision:draft.revision,terms}));
    navigation.close('glossary');navigation.close('results');termDirty=false;$('glossary').hidden=true;$('results').hidden=true;summary();notice(`已保存 ${terms.length} 条术语。`);
  });
  bind('review',async()=>{
    clean();const data=await request('review',{limit:100});const panel=showResults(`全文检查 · ${data.matched} 行需复核${data.matched>100?'，显示前 100 行':''}`);
    for(const item of data.items)panel.append(node('p',`第 ${item.line} 行　`+item.issues.map(key=>names[key]).join('、'),'issue'));
  });
  bind('export',async()=>{clean();const data=await request('export');notice(`已导出 ${data.count} 行：${data.file}`);});
  return navigation;
}
