# -*- coding: utf-8 -*-
"""发布流程：测试版自测 -> 同步生产版 -> 生产件复验。

⚠️ 2026-10-17 补：**说明书也要一起同步**。
   原来这个脚本只搬 exe，导致生产版的「使用说明.txt」一直停在旧版本
   （实测 2026-10-17 时它还停在 10-12 的 v2.2.0 稿，里面写着
   "校园网访问 GitHub 经常不通" —— 而检查更新早就换 Gitee 了）。
   用户主要用生产版，说明书比程序更早被他翻开，不同步等于文档在骗人。
"""
import os
import shutil
import subprocess
import time

SRC = r'D:\Projects\campus-net-helper\dist\CampusNetHelper.exe'
MANUAL_SRC = r'D:\Projects\campus-net-helper\release\使用说明.txt'
TEST = r'D:\Tools\校园网助手-测试版\校园网助手-测试版.exe'
TEST_DIR = r'D:\Tools\校园网助手-测试版'
PROD_DIR = r'D:\Tools\校园网助手'
PROD = os.path.join(PROD_DIR, '校园网助手.exe')
RES = os.path.join(os.environ['TEMP'], 'campusnet-selftest.txt')


def selftest(exe, label):
    if os.path.exists(RES):
        os.remove(RES)
    r = subprocess.run([exe, '--selftest'], capture_output=True, timeout=200)
    time.sleep(0.4)
    if not os.path.exists(RES):
        return '%s: 没出结果文件 (exit=%d)' % (label, r.returncode)
    t = open(RES, encoding='utf-8-sig', errors='replace').read()
    cases = [l.strip() for l in t.split('\n') if l.strip().startswith('---- 用例')]
    res = [l.strip() for l in t.split('\n') if l.strip().startswith('结果：')]
    # ⚠️ 2026-10-17 修：原来用 `'通过' in x` 统计，
    #    会把「不通过」也算成通过 —— 哪怕全红它也打印"全部通过"，
    #    这个假绿害过一整次发版（10-14 那次报告里明明写着「不通过」）。
    #    必须按开头精确匹配。
    passed = sum(1 for x in res if x.startswith('结果：通过'))
    bad = [c.replace('---- 用例：', '').replace(' ----', '')
           for c, x in zip(cases, res) if not x.startswith('结果：通过')]
    s = '%s: %d/%d 通过' % (label, passed, len(res))
    if bad:
        s += '  ← 失败: ' + '; '.join(bad)
    return s


# ① 部署到测试版并自测
shutil.copy2(SRC, TEST)
print('[1] 测试版已更新 (%d bytes)' % os.path.getsize(TEST))
print('    ' + selftest(TEST, '测试版自测'))

# ①.5 说明书也同步到测试版目录
if os.path.exists(MANUAL_SRC):
    t_m = os.path.join(TEST_DIR, '使用说明.txt')
    shutil.copy2(MANUAL_SRC, t_m)
    print('[1.5] 测试版说明书已更新 (%d bytes)' % os.path.getsize(t_m))
else:
    print('[1.5] !! 找不到 release\\使用说明.txt，测试版说明书未更新')

# ② 备份生产版
ver = None
try:
    import ctypes
    from ctypes import wintypes
    v = ctypes.WinDLL('version')
    v.GetFileVersionInfoSizeW.restype = wintypes.DWORD
    n = v.GetFileVersionInfoSizeW(PROD, None)
    buf = ctypes.create_string_buffer(n)
    v.GetFileVersionInfoW(PROD, 0, n, buf)
    p, ln = ctypes.c_void_p(), wintypes.UINT()
    if v.VerQueryValueW(buf, '\\', ctypes.byref(p), ctypes.byref(ln)):
        a = ctypes.cast(p, ctypes.POINTER(wintypes.DWORD * (ln.value // 4))).contents
        ver = '%d.%d.%d' % (a[2] >> 16, a[2] & 0xffff, a[3] >> 16)
except Exception:
    pass
bakname = '校园网助手.exe.v%s.bak' % (ver or 'old')
bak = os.path.join(PROD_DIR, bakname)
if not os.path.exists(bak):
    shutil.copy2(PROD, bak)
    print('[2] 已备份旧生产版 -> %s' % bakname)
else:
    print('[2] 备份已存在，跳过: %s' % bakname)

# ③ 同步生产版
shutil.copy2(SRC, PROD)
print('[3] 已同步生产版 (%d bytes)' % os.path.getsize(PROD))

# ③.5 说明书也同步到生产版目录
if os.path.exists(MANUAL_SRC):
    p_m = os.path.join(PROD_DIR, '使用说明.txt')
    shutil.copy2(MANUAL_SRC, p_m)
    print('[3.5] 生产版说明书已更新 (%d bytes)' % os.path.getsize(p_m))
else:
    print('[3.5] !! 找不到 release\\使用说明.txt，生产版说明书未更新')

# ④ 生产件复验
print('    ' + selftest(PROD, '生产件复验'))

# ⑤ 收盘校验：三处 exe + 两处说明书必须逐字节一致
import hashlib


def sha(p):
    h = hashlib.sha256()
    with open(p, 'rb') as f:
        for c in iter(lambda: f.read(1 << 20), b''):
            h.update(c)
    return h.hexdigest()


print('')
print('===== 收盘校验 =====')
exe_hashes = {}
for label, path in (('dist', SRC), ('测试版', TEST), ('生产版', PROD)):
    if os.path.exists(path):
        exe_hashes[label] = sha(path)
        print('  %-8s %s  %d B' % (label, exe_hashes[label][:16], os.path.getsize(path)))
print('  exe 三处一致 = %s' % (len(set(exe_hashes.values())) == 1))

man_hashes = {}
for label, path in (('release', MANUAL_SRC),
                    ('测试版', os.path.join(TEST_DIR, '使用说明.txt')),
                    ('生产版', os.path.join(PROD_DIR, '使用说明.txt'))):
    if os.path.exists(path):
        man_hashes[label] = sha(path)
        print('  %-8s说明书 %s  %d B' % (label, man_hashes[label][:16][:8], os.path.getsize(path)))
print('  说明书三处一致 = %s' % (len(set(man_hashes.values())) == 1))
