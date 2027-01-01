import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import threading

build = Path(sys.argv[1]).resolve(strict=True)
root = Path(tempfile.mkdtemp(prefix='cases-', dir=build.parent))
passed = 0

def check(name, ok):
    global passed
    if not ok:
        raise AssertionError(name)
    print('PASS', name)
    passed += 1

class Module:
    def __init__(self, project):
        self.ident = project.lower()
        self.data = root / self.ident
        self.data.mkdir(exist_ok=True)
        binary = build / 'bin' / project / 'debug' / (self.ident + '.dll')
        self.proc = subprocess.Popen(['dotnet', str(binary)], cwd=root, stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True, encoding='utf-8', env=dict(os.environ, HY_MODULE_DATA=str(self.data), HY_MODULE_ID=self.ident))
        self.timer = threading.Timer(45, self.proc.kill)
        self.timer.start()
        self.n = 0

    def send(self, method, **args):
        self.n += 1
        self.proc.stdin.write(json.dumps(dict(jsonrpc='2.0', id=self.n, method=method, params=args)) + '\n')
        self.proc.stdin.flush()
        return self.n

    def call(self, method, error=None, **args):
        n = self.send(method, **args)
        msg = json.loads(self.proc.stdout.readline())
        if msg['id'] != n or msg['jsonrpc'] != '2.0' or msg.get('error', {}).get('message') != error:
            raise AssertionError((method, error, msg))
        if error:
            check(method + '/' + error, 'result' not in msg)
        else:
            return msg['result']

    def __enter__(self):
        self.call('health', 'not_initialized')
        self.call('hello', 'incompatible_host', moduleId=self.ident, apiVersion=0)
        hello = self.call('hello', moduleId=self.ident, apiVersion=1, hostVersion='1.1.0')
        check(self.ident + '/handshake', hello['moduleId'] == self.ident and hello['apiVersion'] == 1 and self.call('health')['status'] == 'ok')
        self.call('invalid', 'method_not_found')
        return self

    def __exit__(self, exc, *_):
        try:
            if not exc:
                check(self.ident + '/shutdown', self.call('shutdown')['ok'] and self.proc.wait(5) == 0)
        finally:
            self.timer.cancel()
            if self.proc.poll() is None:
                self.proc.kill()
                self.proc.wait()

samples = root / '样本 01'
for name in ['日暮/game.EXE', '日暮/Config.exe', '日暮/Setup64.exe', 'unins000.exe', 'Redist/skip.exe', 'savedata/skip.exe', '二/星.exe', '二/星.dat', '1/2/3/4/5/6/skip.exe']:
    f = samples / name
    f.parent.mkdir(parents=True, exist_ok=True)
    f.write_bytes(b'test only')
with Module('GameCenter') as g:
    for path in ['.', str(samples.anchor), r'\\invalid\share', str(samples) + ':test']:
        g.call('library.scan', 'invalid_path', directory=path)
    def scan():
        return g.call('library.scan', directory=str(samples))['candidates']
    old = scan()
    check('filter_depth_names', sorted(x['name'] for x in old) == sorted(['星', '日暮']))
    check('no_auto_add', not g.call('library.list')['games'])
    new = scan()
    g.call('library.add', 'unknown_candidate', candidate=old[0]['id'])
    first, second = [{key: x[key] for key in ('id', 'name', 'executable')} for x in new]
    check('add', g.call('library.add', candidate=first['id'])['added'])
    check('dedup', not g.call('library.add', candidate=first['id'])['added'])
    Path(second['executable']).rename(samples / 'moved.sample')
    g.call('library.add', 'candidate_missing', candidate=second['id'])
    check('available', g.call('library.list')['games'] == [dict(first, available=True)])
    many = root / 'many'
    many.mkdir()
    for i in range(501):
        (many / f'g{i}.exe').touch()
    scan_id = g.send('library.scan', directory=str(many))
    health_id = g.send('health')
    messages = [json.loads(g.proc.stdout.readline()) for _ in range(2)]
    responses = {m['id']: m['result'] for m in messages}
    limited = responses[scan_id]
    check('heartbeat_and_limit', responses[health_id]['status'] == 'ok' and len(limited['candidates']) == 1 and len(limited['candidates'][0]['choices']) == 500 and limited['truncated'])
with Module('GameCenter') as g:
    check('persisted', g.call('library.list')['games'] == [dict(first, available=True)])
    next_id = scan()[0]['id']
    check('dedup_rescan', not g.call('library.add', candidate=next_id)['added'])
    db = g.data / 'games.json'
    db.write_bytes(b'{bad')
    g.call('library.add', 'invalid_data', candidate=next_id)
    check('invalid_not_overwritten', db.read_bytes() == b'{bad')
    db.write_text(json.dumps([first]), encoding='utf-8')
    Path(first['executable']).rename(samples / 'missing.sample')
    check('missing_marked', not g.call('library.list')['games'][0]['available'])

with Module('Translation') as t:
    def extract(data, ext='txt', encoding='auto', error=None):
        file = samples / ('对白.' + ext)
        file.write_bytes(data)
        result = t.call('text.extract', error, file=str(file), encoding=encoding)
        if file.read_bytes() != data:
            raise AssertionError('source modified')
        return result
    def export(draft, error=None):
        return t.call('text.export', error, draftId=draft['draftId'])
    for codec, prefix, label in [('utf-8', b'', 'utf-8'), ('utf-8', b'\xef\xbb\xbf', 'utf-8'), ('utf-16le', b'\xff\xfe', 'utf-16le'), ('utf-16be', b'\xfe\xff', 'utf-16be')]:
        row = extract(prefix + '夕方の窓'.encode(codec))
        check('decode_' + codec, row['encoding'] == label and row['inferred'] == (not prefix) and row['preview'][0]['original'] == '夕方の窓')
    for codec, text in [('cp932', 'おはよう'), ('gbk', '早上好'), ('utf-16le', '剧本'), ('utf-16be', '剧本')]:
        row = extract(text.encode(codec), encoding=codec)
        check('manual_' + codec, not row['inferred'] and row['preview'][0]['original'] == text)
    extract('あ'.encode('cp932'), error='choose_cp932_or_gbk')
    extract(b'\xff\xfe\x00\x00', error='unsupported_encoding')
    extract(b'\xef\xbb\xbf\xff', error='invalid_encoding')
    extract(b'\x00ab', error='binary_content')
    extract(b'\x01ab', error='binary_content')
    extract(b'abc', 'dll', error='unsupported_format')
    extract(b'\n \r\n', error='no_text')
    extract(b'x' * 16385, error='text_limit')
    extract(b'x\n' * 50001, error='text_limit')
    extract(b'x' * (4194304 + 1), error='file_too_large')
    ks = extract(';注释\n*场景\n @标签\r\n\n  对白'.encode(), 'ks')
    check('ks_line', ks['preview'] == [dict(line=5, original='  对白', translation='')])
    data = (' # comment\n' + '\n'.join('  台词' + str(i) for i in range(25))).encode()
    rpy = extract(data, 'rpy')
    check('preview', len(rpy['preview']) == 20 and rpy['count'] == 25 and rpy['preview'][0]['line'] == 2)
    export(ks, 'unknown_draft')
    dest = Path(export(rpy)['file'])
    output = json.loads(dest.read_bytes())
    check('export_full', dest.parent == t.data and output['lines'] == [dict(line=i+2, original='  台词' + str(i), translation='') for i in range(25)])
    dest.write_bytes(b'edited')
    export(rpy, 'already_exported')
    check('no_overwrite', dest.read_bytes() == b'edited' and (samples / '对白.rpy').read_bytes() == data)
    check('no_temp', not list(root.rglob('*.tmp')))
# Separate synthetic games: no PE images, only marker bytes. Keep original fixtures intact.
collection = root / '目录分组'
folders = {
    '【PC】花园/【PC】花园': ['Garden.exe','GardenCHS.exe','Garden_1_12版本安装补丁.exe','补丁/汉化补丁/Garden.exe','补丁/解密补丁/krz_xp3conv.exe','18年修正补丁/花园修正补丁/GardenCHS.exe','Garden_patch_v1_10.exe','补丁/1/GardenCHS.exe','补丁/2/GardenCHS.exe','补丁/3/GardenCHS.exe','补丁/4/GardenCHS.exe','补丁/5/Garden.exe','补丁/6/Garden.exe'],
    '远方creative/クリエイティブ': ['delfile.exe','unins000.exe','faraway.exe'],
    '蓝月礼仪': ['エンジン設定.exe','月の物語.exe','蓝月礼仪_v1.21.exe']
}
for directory, names in folders.items():
    for filename in names:
        file = collection / directory / filename
        file.parent.mkdir(exist_ok=True, parents=True)
        file.write_bytes(b'fixture')
original = {f: f.read_bytes() for f in collection.rglob('*.exe')}
with Module('GameCenter') as g:
    def grouped():
        result = g.call('library.scan', directory=str(collection))
        return {v['name']:v for v in result['candidates']}, result['excluded']
    groups, excluded = grouped()
    check('19 files in three groups', len(original)==19 and len(groups)==3 and len(excluded)==14 and all('id' not in x for x in excluded))
    check('wrapper and maintenance tools', [x['file'] for x in groups['远方creative']['choices']]==['faraway.exe'])
    check('version alone is not a patch', len(groups['蓝月礼仪']['choices'])==2 and any('v1.21' in x['file'] for x in groups['蓝月礼仪']['choices']))
    flower=groups['花园']
    chs, base = flower['choices']
    check('chs is a hint, archive copies excluded', chs['chineseHint'] and not base['chineseHint'] and chs['file']=='GardenCHS.exe')
    game=g.call('library.add',candidate=base['id'])['game']
    gid=game['id']
    check('same folder no duplicate', not g.call('library.add',candidate=chs['id'])['added'])
    g.call('library.update',id=gid,revision=0,changes={'favorite':True,'notes':'保留'})
    patch=root/'sample.patch'
    patch.write_bytes(b'patch fixture')
    patch_id=g.call('patch.importFile',gameId=gid,file=str(patch))['patchId']
    groups,_=grouped()
    check('rescan respects selection', groups['花园']['existing']['id']==gid and groups['花园']['choices'][0]['file']=='Garden.exe')
    g.call('library.update','unknown_candidate',id=gid,revision=1,changes={'candidate':chs['id']})
    g.call('library.update','wrong_folder',id=gid,revision=1,changes={'candidate':groups['蓝月礼仪']['id']})
    change={'candidate':groups['花园']['choices'][1]['id']}
    g.call('library.update','stale_revision',id=gid,revision=0,changes=change)
    switched=g.call('library.update',id=gid,revision=1,changes=change)['game']
    check('switch keeps metadata', switched['id']==gid and switched['revision']==2 and switched['favorite'] and switched['notes']=='保留' and switched['executable'].endswith('GardenCHS.exe'))
    check('switch keeps patch',g.call('patch.list',gameId=gid)['items'][0]['patchId']==patch_id)
    check('read only source',original=={f:f.read_bytes() for f in collection.rglob('*.exe')})
    db=g.data/'games.json'
    entries=json.loads(db.read_text(encoding='utf-8'))
    db.write_text(json.dumps(entries+[dict(switched,id='f'*32,executable=game['executable'])]),encoding='utf-8')
    check('legacy duplicates never merged', grouped()[0]['花园']['conflict'] and len(g.call('library.list')['games'])==3)
    db.write_text(json.dumps([entries[0]]),encoding='utf-8')
baseline = passed
library = root / 'library'
for folder in ['春', '夏']:
    (library / folder).mkdir(parents=True)
    (library / folder / 'game.exe').write_bytes(b'not executable')
with Module('GameCenter') as g:
    before = g.call('library.query')
    check('legacy_missing', before['missing'] == 1 and before['items'][0]['game']['status'] == 'planned')
    a, b = g.call('library.scan', directory=str(library))['candidates']
    check('same_file_name', a['id'] != b['id'] and all(g.call('library.add', candidate=x['id'])['added'] for x in (a,b)))
    change = dict(name='初夏', developer='Studio A', notes='周末再玩', status='playing', favorite=True, tags=['  剧情 ', '剧情', 'ADV', 'adv'])
    r = g.call('library.update', id=a['id'], revision=0, changes=change)['game']
    check('metadata', r['revision'] == 1 and r['tags'] == ['剧情','ADV'] and r['executable'] == a['executable'])
    g.call('library.update', 'stale_revision', id=a['id'], revision=0, changes={'hidden':True})
    g.call('library.update', 'invalid_field', id=a['id'], revision=1, changes={'name':'错误','executable':b['executable']})
    g.call('library.update', 'invalid_field', id=a['id'], revision=1, changes={'status':'bad'})
    g.call('library.update', 'invalid_tags', id=a['id'], revision=1, changes={'tags':'tag'})
    g.call('library.update', id=b['id'], revision=0, changes={'hidden':True})
    q = g.call('library.query', keyword='studio', tags=['adv', '剧情'], favorite=True, status='playing', available=True)
    check('combined', q['matched'] == 1 and q['items'][0]['game'] == r)
    check('global_counts', [q[k] for k in ('total','hidden','favorites','missing')] == [3,1,1,1])
    check('hidden', g.call('library.query', hidden=True)['items'][0]['game']['id'] == b['id'])
    check('tag_intersection', g.call('library.query', tags=['adv','不存在'])['matched'] == 0)
    check('pagination', len(g.call('library.query', limit=1, offset=1)['items']) == 1 and g.call('library.query', offset=2)['items'] == [])
    check('originals', all(Path(x['executable']).read_bytes() == b'not executable' for x in (a,b)))
with Module('GameCenter') as g:
    check('persisted_fields', g.call('library.query', keyword='周末')['items'][0]['game'] == r)

script = samples / '章节.ks'
raw = ';注释\n今日は\n\n今日は\n桜[name] %s\\n\n昨日\nあした\n終わり'.encode()
script.write_bytes(raw)
with Module('Translation') as t, Module('Translation') as other:
    t.call('text.resume', 'no_checkpoint', file=str(script))
    d = t.call('text.extract', file=str(script))['draftId']
    d2 = other.call('text.extract', file=str(script))['draftId']
    def op(method, error=None, **args):
        return t.call('text.' + method, error, draftId=d, **args)
    def edit(line, translation):
        return dict(line=line, translation=translation)
    check('page', [x['line'] for x in op('page', offset=1, limit=2)['items']] == [4,5])
    op('edit', 'invalid_edit', revision=0, edits=[edit(2,'错'),edit(3,'空行')])
    op('edit', 'invalid_edit', revision=0, edits=[edit(2,'错'),edit(2,'冲突')])
    check('atomic_invalid_batch', op('page')['translated'] == 0)
    terms = [dict(source='桜', target='樱花')]
    op('terms', 'duplicate_term', revision=0, terms=terms*2)
    check('terms', op('terms', revision=0, terms=terms)['revision'] == 1)
    other.call('text.edit', 'stale_revision', draftId=d2, revision=0, edits=[edit(2,'冲突')])
    op('edit', 'stale_revision', revision=0, edits=[edit(2,'冲突')])
    check('edit', op('edit', revision=1, edits=[edit(2,'你好'),edit(5,'花'),edit(6,'昨日'),edit(7,'明天かな')])['translated'] == 4)
    check('exact_memory', op('lookup', original='今日は')['translation'] == '你好')
    check('terms_suggest', op('lookup', original='桜が咲く')['terms'] == [dict(key='桜',value='樱花')])
    report = op('review')
    print('REVIEW', report)
    check('review', report['totals'] == dict(untranslated=2, controls=1, terminology=1, kana=1, unchanged=1) and report['matched'] == 5)
    check('review_filter', op('review', issue='controls')['items'] == [dict(line=5, issues=['controls','terminology'])])
    first_export = Path(op('export')['file'])
    op('edit', revision=2, edits=[edit(4,'今天'),edit(5,'樱花[name] %s\\n')])
    lookup = op('lookup', original='今日は')
    print('LOOKUP', json.dumps(lookup, ensure_ascii=False))
    check('ambiguity', lookup['ambiguous'] and lookup['translation'] is None and lookup['alternatives'] == ['你好','今天'])
    check('fixed', op('review', issue='controls')['matched'] == op('review', issue='terminology')['matched'] == 0)
    check('search', op('page', search='樱花')['items'][0]['line'] == 5)
    second_export = Path(op('export')['file'])
    check('exports', first_export != second_export and json.loads(first_export.read_bytes())['lines'][1]['translation'] == '' and json.loads(second_export.read_bytes())['lines'][1]['translation'] == '今天')
    check('immutable', raw == script.read_bytes())
with Module('Translation') as t:
    resumed = t.call('text.resume', file=str(script))
    check('resume', resumed['revision'] == 3 and resumed['translated'] == 5 and resumed['terms'] == {'桜':'樱花'} and resumed['preview'][1]['translation'] == '今天')
    d = resumed['draftId']
    check('clear', op('edit', revision=3, edits=[edit(4,'')])['translated'] == 4 and op('lookup',original='今日は')['translation'] == '你好')
    other_path = root / script.name
    other_path.write_bytes(raw)
    t.call('text.resume', 'no_checkpoint', file=str(other_path))
    script.write_bytes(raw + b'!')
    t.call('text.resume', 'no_checkpoint', file=str(script))
    check('changed_source_isolated', t.call('text.extract', file=str(script))['translated'] == 0)
    script.write_bytes(raw)
    check('reopen', t.call('text.extract', file=str(script))['revision'] == 4)
    check('temp_after_edits', not list(root.rglob('*.tmp')))
before_patches = passed
folder = root / '汉化补丁'
(folder / 'data').mkdir(parents=True)
archive = root / '补丁.zip'
archive.write_bytes(b'package only')
source = folder / 'data' / '剧情.ks'
source.write_bytes(b'old text')
(folder / 'patch.xp3').write_bytes(b'non-executable sample')
output = root / 'restore'
output.mkdir()
with Module('GameCenter') as g:
    def patch(action, error=None, game=a['id'], **args):
        return g.call('patch.'+action, error, gameId=game, **args)
    check('patch_empty', patch('list')['items'] == [])
    patch('list', 'unknown_game', game='0'*32)
    patch('importFolder', 'patch_overlap', directory=str(library))
    patch('importFile', 'patch_overlap', file=a['executable'])
    patch('importFolder', 'empty_patch', directory=str(output))
    patch('importFile', 'invalid_label', file=str(archive), version='x'*65)
    patch('importFile', 'invalid_path', file='../patch.zip')
    def snapshot(version):
        return patch('importFolder', name='汉化补丁', version=version, note='手工备份', directory=str(folder))
    one = snapshot('1.0')
    source.write_bytes(b'new text')
    two = snapshot('2.0')
    check('version_ids', one['patchId'] != two['patchId'] and one['count'] == two['count'] == 2)
    check('version_labels', [v['version'] for v in patch('list')['items']] == ['2.0','1.0'])
    check('per_game', not patch('list',game=b['id'])['items'])
    patch('verify','unknown_patch',game=b['id'],patchId=one['patchId'])
    patch('restore','unknown_patch',game=b['id'],patchId=one['patchId'],directory=str(output))
    patch('inspect','unknown_patch',patchId='../'+one['patchId'])
    check('paths', sorted(f['path'] for f in patch('inspect',patchId=one['patchId'])['files']) == ['data/剧情.ks','patch.xp3'])
    check('hash_ok', patch('verify',patchId=one['patchId'])['verified'])
    patch('restore','patch_overlap',patchId=one['patchId'],directory=str(g.data))
    def restore(s):
        return Path(patch('restore',patchId=s['patchId'],directory=str(output))['directory'])
    old = restore(one)
    check('old_files', (old / 'data/剧情.ks').read_bytes() == b'old text' and (old / 'patch.xp3').read_bytes() == b'non-executable sample')
    (old / 'data/剧情.ks').write_bytes(b'edited locally')
    again = restore(one)
    check('non_destructive', old != again and (old / 'data/剧情.ks').read_bytes() == b'edited locally' and (again / 'data/剧情.ks').read_bytes() == b'old text')
    check('version_restore', (restore(two) / 'data/剧情.ks').read_bytes() == b'new text')
    check('archive', patch('archive',patchId=one['patchId'],archived=True)['archived'])
    g.call('library.update',id=a['id'],revision=1,changes={'name':'改名测试'})
    single = patch('importFile',game=b['id'],file=str(archive))
    check('single_file', single['name']==archive.name and single['count']==1)
    check('separate_slot', len(patch('list',game=b['id'])['items'])==1)
with Module('GameCenter') as g:
    check('archive_persisted_after_rename', [x['archived'] for x in patch('list')['items']] == [False,True])
    check('unarchive', not patch('archive',patchId=one['patchId'],archived=False)['archived'])
    restored = patch('restore',game=b['id'],patchId=single['patchId'],directory=str(output))
    check('single_restore', (Path(restored['directory']) / archive.name).read_bytes()==b'package only')
    vault = g.data / 'patches' / a['id']
    target = vault / two['patchId'] / '000001.bin'
    target.write_bytes(b'X'*target.stat().st_size)
    existing = set(output.iterdir())
    patch('verify','patch_damaged',patchId=two['patchId'])
    patch('restore','patch_damaged',patchId=two['patchId'],directory=str(output))
    check('failed_restore_rollback', set(output.iterdir()) == existing)
    (vault / two['patchId'] / 'manifest.json').write_bytes(b'{}')
    info = patch('list')
    check('corrupt_slot_isolated', info['damaged']==[two['patchId']] and info['items'][0]['patchId']==one['patchId'])
    check('retained_sources', source.read_bytes()==b'new text' and archive.read_bytes()==b'package only' and Path(a['executable']).read_bytes()==b'not executable')
    check('no_staging', not list(root.rglob('.hy-pending-*')))
with Module('GameCenter') as g:
    game=next(x['game'] for x in g.call('library.query')['items'] if x['game']['id']==a['id'])
    ident={'gameId':game['id'],'revision':game['revision']}
    for method in ['library.launch','library.reveal']:
        check('resolve only '+method,g.call(method,**ident)['executable']==game['executable'])
        g.call(method,'invalid_params',**ident,path=game['executable'])
        g.call(method,'stale_revision',gameId=game['id'],revision=game['revision']+1)
        g.call(method,'unknown_game',gameId='0'*32,revision=0)
    saves=Path(game['executable']).parent/'savedata'
    saves.mkdir()
    slot=saves/'slot1.sav'
    slot.write_bytes(b'progress A')
    check('save vault initially empty',not g.call('save.list',gameId=game['id'])['items'])
    def locate(): return g.call('save.discover',gameId=game['id'])
    parent=saves.parent
    for sub in ['game/saves','www/save','补丁/savedata','backup/save','SaveGame']:
        (parent/sub).mkdir(parents=True,exist_ok=True)
    for sub in ['game/saves/x.save','www/save/file1.rpgsave','补丁/savedata/slot.sav','backup/save/backup.sav','Save01.rvdata2','Actors.rvdata2','data.bin']:
        (parent/sub).write_bytes(b'sample')
    located=locate()['items']
    check('save folders and loose slots only',{Path(x['path']).relative_to(parent).as_posix().lower() for x in located}=={'savedata','game/saves','www/save','savegame','save01.rvdata2'})
    check('empty folder explained',any(x['count']==0 and not x['modified'] for x in located))
    check('metadata only; discovery made no backup',not g.call('save.list',gameId=game['id'])['items'] and not (g.data/('save-source-'+game['id']+'.json')).exists())
    def localchoice(): return next(x for x in locate()['items'] if Path(x['path'])==saves)
    target=localchoice()
    check('preview metadata',target['modified'] and target['count']==1 and target['size']==len(b'progress A') and target['hasSaveFiles'])
    g.call('save.backup','unknown_candidate',gameId=b['id'],candidate=target['id'])
    g.call('save.backup','invalid_params',gameId=game['id'],candidate=target['id'],directory=str(parent))
    locate()
    g.call('save.backup','unknown_candidate',gameId=game['id'],candidate=target['id'])
    target=localchoice(); slot.write_bytes(b'new progress')
    g.call('save.backup','save_changed',gameId=game['id'],candidate=target['id'],remember=True)
    check('failed backup does not remember',not locate()['pinned'])
    slot.write_bytes(b'progress A')
    auto=g.call('save.backup',gameId=game['id'],candidate=localchoice()['id'],remember=True,name='发现备份')
    check('recognized source backed up',auto['name']=='发现备份' and auto['count']==1 and locate()['items'][0]['remembered'])
    check('other game not pinned',not g.call('save.discover',gameId=b['id'])['pinned'])
    entry=g.call('save.importFolder',gameId=game['id'],directory=str(saves),name='第一章')
    key={'gameId':game['id'],'patchId':entry['patchId']}
    slot.write_bytes(b'progress B')
    second=g.call('save.importFile',gameId=game['id'],file=str(slot))
    check('distinct save versions',entry['patchId']!=second['patchId'])
    check('verify save',g.call('save.verify',**key)['verified'])
    check('inspect save',g.call('save.inspect',**key)['files'][0]['path']=='slot1.sav')
    g.call('patch.verify','unknown_patch',**key)
    g.call('save.verify','unknown_patch',gameId=b['id'],patchId=entry['patchId'])
    g.call('save.importFolder','patch_overlap',gameId=game['id'],directory=str(saves.parent))
    destination=Path(g.call('save.restore',**key,directory=str(output))['directory'])
    check('restore save without overwriting',destination.name.startswith('存档-') and (destination/slot.name).read_bytes()==b'progress A' and slot.read_bytes()==b'progress B')
    check('archive save',g.call('save.archive',**key,archived=True)['archived'])
    check('unarchive save',not g.call('save.archive',**key,archived=False)['archived'])
    (g.data/'saves'/game['id']/key['patchId']/'000000.bin').write_bytes(b'corrupt')
    g.call('save.restore','patch_damaged',**key,directory=str(output))
    Path(game['executable']).rename(saves.parent/'moved.fixture')
    g.call('library.launch','candidate_missing',**ident)
    check('reveal still resolves parent',g.call('library.reveal',**ident)['id']==game['id'])
with Module('GameCenter') as g:
    found=locate()
    check('save source survives restart',found['pinned']==str(saves) and found['items'][0]['remembered'] and not found['invalid'])
    saves.rename(parent/'offline')
    check('remembered path missing',locate()['invalid'])
    g.call('save.forget',gameId=game['id'])
    check('forget source retains history',not locate()['pinned'] and g.call('save.verify',gameId=game['id'],patchId=auto['patchId'])['verified'])
    g.call('save.importFile',gameId=game['id'],file=str(parent/'offline'/slot.name),remember=True)
    check('manual file remembered',locate()['items'][0]['remembered'] and not locate()['items'][0]['folder'])
print(f'BASELINE={baseline} EXTENDED={before_patches-baseline} PATCH_AND_LIBRARY={passed-before_patches}')
# Manual picks, removal and relinking operate only on fixture data.
manual=root/'manual'/'日光'
manual.mkdir(parents=True)
exe=manual/'config.exe';exe.write_bytes(b'not a program')
slot=manual/'slot1.sav';slot.write_bytes(b'first')
newdir=root/'relocated';newdir.mkdir();newexe=newdir/'new.exe';newexe.write_bytes(b'new')
with Module('GameCenter') as g:
    def pick(path): return g.call('library.pick',file=str(path))['candidate']
    prev=g.call('library.query')['total']
    g.call('library.pick','invalid_launcher',file=str(slot))
    old=g.call('library.pick',file=str(exe))
    check('manual preview without add',old['warning'] and g.call('library.query')['total']==prev)
    current=pick(exe)
    g.call('library.attach','unknown_candidate',candidate=old['candidate'])
    item=g.call('library.attach',candidate=current)['game']; gid=item['id']
    g.call('library.attach','unknown_candidate',candidate=current)
    g.call('library.attach','folder_in_use',candidate=pick(exe))
    g.call('library.update',id=gid,revision=0,changes=dict(favorite=True,hidden=True,notes='保留资料'))
    snapshot=g.call('save.importFile',gameId=gid,file=str(slot),remember=True)['patchId']
    patch=g.call('patch.importFile',gameId=gid,file=str(slot))['patchId']
    g.call('library.remove','stale_revision',gameId=gid,revision=0)
    g.call('library.remove',gameId=gid,revision=1)
    check('removed not counted',g.call('library.query')['total']==prev and all(x['id']!=gid for x in g.call('library.list')['games']))
    g.call('library.launch','unknown_game',gameId=gid,revision=2)
    g.call('save.list','unknown_game',gameId=gid)
    g.call('library.update','unknown_game',id=gid,revision=2,changes={'notes':'no'})
    g.call('library.attach','already_removed',candidate=pick(exe))
with Module('GameCenter') as g:
    removed=g.call('library.query',removed=True)
    check('removed survives restart',removed['matched']==1 and removed['items'][0]['game']['id']==gid)
    g.call('library.restore','stale_revision',gameId=gid,revision=1)
    restored=g.call('library.restore',gameId=gid,revision=2)['game']
    check('restore hidden favorite and notes',restored['hidden'] and restored['favorite'] and restored['notes']=='保留资料')
    check('restore source',g.call('save.discover',gameId=gid)['pinned']==str(slot))
    temp=pick(newexe);newexe.rename(newdir/'absent')
    g.call('library.attach','candidate_missing',candidate=temp,gameId=gid,revision=3)
    (newdir/'absent').rename(newexe)
    g.call('library.attach','stale_revision',candidate=pick(newexe),gameId=gid,revision=2)
    moved=g.call('library.attach',candidate=pick(newexe),gameId=gid,revision=3)
    check('move preserves identity',moved['resetSource'] and moved['game']['id']==gid and moved['game']['executable']==str(newexe))
    check('old source not traversed',not g.call('save.discover',gameId=gid)['items'])
    check('old save and patch retained',g.call('save.verify',gameId=gid,patchId=snapshot)['verified'] and g.call('patch.verify',gameId=gid,patchId=patch)['verified'])
    check('old and new originals unchanged',slot.read_bytes()==b'first' and exe.read_bytes()==b'not a program' and newexe.read_bytes()==b'new')
print(f'SUMMARY ok={passed} fail=0 total={passed}')
