"""Build the unsigned LocalDesk ARM64 archive. Requires Clang, LLD and Python 3."""
import os, plistlib, subprocess, sys, struct, zipfile, shutil
from pathlib import Path
src=Path(__file__).resolve().parent
tools=Path(sys.argv[1]).resolve();out=Path(sys.argv[2]).resolve()
clang=sys.argv[3];lld=sys.argv[4]
tools.mkdir(exist_ok=True,parents=True);out.mkdir(exist_ok=True,parents=True)
b=tools/'mobile.o'
def run(command):
    subprocess.run(list(map(str,command)),cwd=src,check=True)
run([clang]+(['clang'] if Path(clang).stem=='zig' else [])+['-target','arm64-apple-ios16.4','-nostdinc','-Oz','-fblocks','-fobjc-arc','-Wall','-Werror','-c','main.m','-o',b])
# Only declarations. All implementations are provided by the phone's own system frameworks.
def stub(name,location,symbols,classes):
    p=tools/(name+'.tbd')
    meta=['--- !tapi-tbd','tbd-version: 4','targets: [ arm64-ios ]',"install-name: '"+location+"'","exports:","  - targets: [ arm64-ios ]"]
    if symbols:meta+=["    symbols: [ "+", ".join(symbols.split())+" ]"]
    if classes:meta+=["    objc-classes: [ "+", ".join(classes.split())+" ]"]
    p.write_text('\n'.join(meta+['...','']),'ascii')
    return p
def fw(name,classes,symbols=''):
    return stub(name,'/System/Library/Frameworks/'+name+'.framework/'+name,symbols,classes)
libs=[
    stub('System','/usr/lib/libSystem.B.dylib','__Block_object_assign __Block_object_dispose __NSConcreteStackBlock __NSConcreteGlobalBlock __Unwind_Resume dyld_stub_binder ___stack_chk_guard ___stack_chk_fail _memcpy _memset',''),
    stub('objc','/usr/lib/libobjc.A.dylib','___objc_personality_v0 __objc_empty_cache _objc_alloc _objc_alloc_init _objc_autoreleasePoolPop _objc_autoreleasePoolPush _objc_autoreleaseReturnValue _objc_copyWeak _objc_destroyWeak _objc_initWeak _objc_loadWeakRetained _objc_msgSend _objc_msgSendSuper2 _objc_release _objc_retain _objc_retainAutoreleasedReturnValue _objc_setProperty_nonatomic_copy _objc_storeStrong _objc_unsafeClaimAutoreleasedReturnValue','NSObject'),
    fw('CoreFoundation','','___CFConstantStringClassReference'),
    fw('Foundation','NSCharacterSet NSString NSURL NSURLRequest NSUserDefaults'),
    fw('UIKit','UIAlertAction UIAlertController UIButton UIColor UIFont UILabel UIResponder UIViewController UIWindow','_UIApplicationMain'),
    fw('WebKit','WKWebView WKWebViewConfiguration WKWebsiteDataStore')]
exe=tools/'LocalDeskPocket'
run([lld]+(['-flavor','darwin'] if 'rust-lld' in str(lld) else [])+['-arch','arm64','-platform_version','ios','16.4','16.4','-pie','-no_adhoc_codesign','-dead_strip','-x','-o',exe,b,*libs])
icons=dict(CFBundlePrimaryIcon=dict(CFBundleIconFiles=['AppIcon60x60']))
info=dict(CFBundleDevelopmentRegion='en',CFBundleDisplayName='LocalDesk',CFBundleName=exe.name,CFBundleExecutable=exe.name,
    CFBundleIdentifier='app.localdesk.pocket',CFBundleInfoDictionaryVersion='6.0',CFBundlePackageType='APPL',
    CFBundleShortVersionString='2.2.1',CFBundleVersion='222',CFBundleSupportedPlatforms=['iPhoneOS'],LSRequiresIPhoneOS=True,
    MinimumOSVersion='16.4',UIDeviceFamily=[1],UIRequiredDeviceCapabilities=['arm64'],CFBundleIcons=icons,
    NSLocalNetworkUsageDescription='Connect to the LocalDesk Windows app on your own private Tailscale network.',
    UIApplicationSceneManifest=dict(UIApplicationSupportsMultipleScenes=False,UISceneConfigurations=dict(
        UIWindowSceneSessionRoleApplication=[dict(UISceneConfigurationName='LocalDesk',UISceneDelegateClassName='PocketScene')])),
    UILaunchScreen={},UIUserInterfaceStyle='Dark',UIStatusBarStyle='UIStatusBarStyleLightContent',
    UISupportedInterfaceOrientations=['UIInterfaceOrientationPortrait','UIInterfaceOrientationLandscapeLeft','UIInterfaceOrientationLandscapeRight'])
pl=plistlib.dumps(info,fmt=plistlib.FMT_BINARY);(tools/'Info.plist').write_bytes(pl)
ipa=out/'LocalDesk-2.2.1.ipa'
prefix='Payload/LocalDeskPocket.app/'
with zipfile.ZipFile(ipa,'w') as z:
    def write(n,data,mode=0o644):
        item=zipfile.ZipInfo(prefix+n);item.create_system=3;item.external_attr=(0o100000|mode)<<16
        z.writestr(item,data,compress_type=zipfile.ZIP_DEFLATED)
    write('Info.plist',pl);write(exe.name,exe.read_bytes(),0o755)
    for n in ('AppIcon60x60@2x.png','AppIcon60x60@3x.png'):write(n,(src/n).read_bytes())
with zipfile.ZipFile(ipa) as z:
    assert z.testzip()==None
    q=plistlib.loads(z.read(prefix+'Info.plist'));assert q==info
    p=prefix+q['CFBundleExecutable'];data=z.read(p)
    assert (z.getinfo(p).external_attr>>16)&0o111==0o111
    assert b'isHidden\0' in data and b'\0hidden\0' not in data and b'setHidden:\0' in data
    for needle in (b'PocketApp',b'PocketScene',b'PocketController',b'LocalDeskPocket/',b'scene:willConnectToSession:options:'):assert needle in data,needle
    assert b'C:\\Users' not in data and b'pc.tail' not in data and b'__Host-' not in data
    m,arch,sub,kind,num,length,flags,_=struct.unpack_from('<8I',data)
    assert m==0xfeedfacf and arch==0x100000c and kind==2 and flags&0x200000
    cmds=[];off=32;dylibs=[]
    for i in range(num):
        cmd,size=struct.unpack_from('<II',data,off);cmds.append(cmd)
        if cmd==12:dylibs.append(data[off+24:off+size].split(b'\0')[0].decode())
        if cmd==50:assert struct.unpack_from('<II',data,off+8)==(2,0x100400)
        off+=size
    assert 0x80000028 in cmds and 50 in cmds and 0x1d not in cmds and len(dylibs)==6 and off==32+length
    print('Verified unsigned iOS arm64 Mach-O and IPA',len(data),'bytes',dylibs)
