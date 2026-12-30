#if __has_include(<UIKit/UIKit.h>)
#import <UIKit/UIKit.h>
#import <WebKit/WebKit.h>
#define SDK_PROTOCOLS(...) <__VA_ARGS__>
#else
#import "PocketABI.h"
#define SDK_PROTOCOLS(...) <__VA_ARGS__>
#endif

static NSString *const PCKey = @"LocalDeskHost";
static NSString *CleanHost(NSString *input) {
    NSString *s = [input.lowercaseString stringByTrimmingCharactersInSet:[NSCharacterSet whitespaceAndNewlineCharacterSet]];
    if (!s || s.length > 255) return nil;
    NSURL *url = [NSURL URLWithString:[s hasPrefix:@"https://"] ? s : [NSString stringWithFormat:@"https://%@",s]];
    NSString *host = url.host;
    if (![host hasSuffix:@".ts.net"] || host.length < 10) return nil;
    NSString *origin = [NSString stringWithFormat:@"https://%@",host];
    if (![s isEqualToString:host] && ![s isEqualToString:origin] &&
        ![s isEqualToString:[NSString stringWithFormat:@"%@/",origin]] &&
        ![s isEqualToString:[NSString stringWithFormat:@"%@:8443",origin]] &&
        ![s isEqualToString:[NSString stringWithFormat:@"%@:8443/",origin]]) return nil;
    return host;
}

@interface PocketController : UIViewController SDK_PROTOCOLS(WKNavigationDelegate, WKUIDelegate)
@property(nonatomic,strong) WKWebView *browser;
@property(nonatomic,strong) UIButton *setup,*refresh,*connect;
@property(nonatomic,strong) UILabel *label,*heading;
@property(nonatomic,copy) NSString *host,*origin;
@property(nonatomic) BOOL started;
@end

@implementation PocketController
- (UIStatusBarStyle)preferredStatusBarStyle {return UIStatusBarStyleLightContent;}
- (UIButton *)button:(NSString*)title action:(SEL)action {
    UIButton *b = [UIButton buttonWithType:UIButtonTypeSystem];
    [b setTitle:title forState:0];
    [b addTarget:self action:action forControlEvents:UIControlEventTouchUpInside];
    [self.view addSubview:b];return b;
}
- (UILabel *)caption:(UIFont*)font {
    UILabel *label=[UILabel new];
    label.textAlignment=NSTextAlignmentCenter;label.font=font;label.numberOfLines=0;
    label.textColor=[UIColor colorWithRed:.85 green:.93 blue:.91 alpha:1];
    [self.view addSubview:label];return label;
}
- (void)viewDidLoad {
    [super viewDidLoad];self.overrideUserInterfaceStyle=UIUserInterfaceStyleDark;
    self.view.backgroundColor=[UIColor colorWithRed:.063 green:.082 blue:.099 alpha:1];
    self.view.tintColor=[UIColor colorWithRed:.65 green:.90 blue:.80 alpha:1];
    self.heading=[self caption:[UIFont boldSystemFontOfSize:28]];
    self.label=[self caption:[UIFont systemFontOfSize:16]];
    self.setup=[self button:@"PC address" action:@selector(configure)];
    self.refresh=[self button:@"Reload" action:@selector(reloadPage)];
    self.connect=[self button:@"Enter PC address" action:@selector(retry)];
    self.host=CleanHost([[NSUserDefaults standardUserDefaults] stringForKey:PCKey]);
    self.heading.text=@"LocalDesk";
    self.label.text=@"Connect Tailscale, then enter the private link shown in the iPhone companion panel on your PC.";
}
- (void)viewDidLayoutSubviews {
    [super viewDidLayoutSubviews];
    UIEdgeInsets ins=self.view.safeAreaInsets;
    CGFloat w=self.view.bounds.size.width-ins.left-ins.right;
    CGFloat h=self.view.bounds.size.height-ins.top-ins.bottom;
    self.setup.frame=CGRectMake(ins.left+6,ins.top,114,44);
    self.refresh.frame=CGRectMake(ins.left+w-90,ins.top,84,44);
    self.heading.frame=CGRectMake(ins.left+16,ins.top+h/2-104,w-32,44);
    self.label.frame=CGRectMake(ins.left+24,ins.top+h/2-56,w-48,120);
    self.connect.frame=CGRectMake(ins.left+24,ins.top+h/2+68,w-48,48);
    self.browser.frame=CGRectMake(ins.left,ins.top+44,w,h-44);
}
- (void)viewDidAppear:(BOOL)animated {
    [super viewDidAppear:animated];
    if (!self.started){self.started=YES;if(self.host)[self loadPC];}
}
- (void)configure {
    if(self.presentedViewController)return;
    UIAlertController *a=[UIAlertController alertControllerWithTitle:@"Connect to your PC"
        message:@"Paste the HTTPS link from LocalDesk or enter the full PC name ending in .ts.net. Use only a PC you trust." preferredStyle:UIAlertControllerStyleAlert];
    [a addTextFieldWithConfigurationHandler:^(UITextField *t){
        t.text=self.host;t.placeholder=@"pc.example.ts.net";t.keyboardType=UIKeyboardTypeURL;
        t.autocapitalizationType=UITextAutocapitalizationTypeNone;t.autocorrectionType=UITextAutocorrectionTypeNo;
    }];
    __weak UIAlertController *weakAlert=a;
    [a addAction:[UIAlertAction actionWithTitle:@"Cancel" style:UIAlertActionStyleCancel handler:nil]];
    [a addAction:[UIAlertAction actionWithTitle:@"Connect" style:UIAlertActionStyleDefault handler:^(UIAlertAction *action){
        NSString *host=CleanHost(weakAlert.textFields.firstObject.text);
        if (!host) {
            self.browser.hidden=YES;self.heading.text=@"Check the address";
            self.label.text=@"Enter your PC’s full Tailscale DNS name or the private HTTPS link on port 8443.";
            self.connect.hidden=NO;[self.connect setTitle:@"Edit address" forState:0];
            return;
        }
        self.host=host;
        [[NSUserDefaults standardUserDefaults] setObject:host forKey:PCKey];
        [self loadPC];
    }]];
    [self presentViewController:a animated:YES completion:nil];
}
- (void)retry { if([self.heading.text isEqualToString:@"Check the address"]||!self.host)[self configure];else [self loadPC]; }
- (void)reloadPage {
    if(!self.host){[self configure];return;}
    if(self.browser.hidden || !self.browser){[self loadPC];return;}
    UIAlertController *a=[UIAlertController alertControllerWithTitle:@"Reload workspace?" message:@"Unsaved text on this phone will be lost." preferredStyle:UIAlertControllerStyleAlert];
    [a addAction:[UIAlertAction actionWithTitle:@"Cancel" style:UIAlertActionStyleCancel handler:nil]];
    [a addAction:[UIAlertAction actionWithTitle:@"Reload" style:UIAlertActionStyleDefault handler:^(UIAlertAction *action){[self loadPC];}]];
    [self presentViewController:a animated:YES completion:nil];
}
- (void)loadPC {
    if(!self.host)return;
    if(!self.browser){
        WKWebViewConfiguration *config=[WKWebViewConfiguration new];
        config.applicationNameForUserAgent=@"LocalDeskPocket/2.2.1";
        config.websiteDataStore=[WKWebsiteDataStore defaultDataStore];
        self.browser=[[WKWebView alloc] initWithFrame:CGRectMake(0,0,1,1) configuration:config];
        self.browser.navigationDelegate=self;self.browser.UIDelegate=self;
        [self.view addSubview:self.browser];[self.view setNeedsLayout];
    }
    [self.browser stopLoading];self.browser.hidden=YES;self.connect.hidden=YES;
    self.heading.text=@"Connecting…";self.label.text=self.host;
    self.origin=[NSString stringWithFormat:@"https://%@:8443/",self.host];
    NSURL *url=[NSURL URLWithString:self.origin];
    [self.browser loadRequest:[NSURLRequest requestWithURL:url cachePolicy:NSURLRequestReloadIgnoringLocalCacheData timeoutInterval:18]];
}
- (void)offline {
    self.browser.hidden=YES;self.connect.hidden=NO;
    self.heading.text=@"PC unavailable";
    self.label.text=@"Check your Tailscale connection and open LocalDesk Mobile on the PC. Your saved pairing stays on this iPhone.";
    [self.connect setTitle:@"Try again" forState:0];
}
- (void)webView:(WKWebView*)webView decidePolicyForNavigationAction:(WKNavigationAction*)action decisionHandler:(void (^)(WKNavigationActionPolicy))handler {
    handler([action.request.URL.absoluteString isEqualToString:self.origin]?WKNavigationActionPolicyAllow:WKNavigationActionPolicyCancel);
}
- (void)webView:(WKWebView*)webView didFinishNavigation:(WKNavigation*)navigation {
    if([webView.URL.absoluteString isEqualToString:self.origin]) {webView.hidden=NO;self.connect.hidden=YES;}
    else [self offline];
}
- (void)webView:(WKWebView*)webView didFailNavigation:(WKNavigation*)navigation withError:(NSError*)error {if(error.code!=-999)[self offline];}
- (void)webView:(WKWebView*)webView didFailProvisionalNavigation:(WKNavigation*)navigation withError:(NSError*)error {if(error.code!=-999)[self offline];}
- (void)webViewWebContentProcessDidTerminate:(WKWebView*)webView {[self offline];}
- (void)webView:(WKWebView*)webView runJavaScriptConfirmPanelWithMessage:(NSString*)message initiatedByFrame:(WKFrameInfo*)frame completionHandler:(void (^)(BOOL))handler {
    if(self.presentedViewController||![webView.URL.absoluteString isEqualToString:self.origin]){handler(NO);return;}
    UIAlertController *a=[UIAlertController alertControllerWithTitle:@"LocalDesk" message:message preferredStyle:UIAlertControllerStyleAlert];
    [a addAction:[UIAlertAction actionWithTitle:@"Cancel" style:UIAlertActionStyleCancel handler:^(UIAlertAction *action){handler(NO);}]];
    [a addAction:[UIAlertAction actionWithTitle:@"Confirm" style:UIAlertActionStyleDefault handler:^(UIAlertAction *action){handler(YES);}]];
    [self presentViewController:a animated:YES completion:nil];
}
@end

@interface PocketScene : UIResponder SDK_PROTOCOLS(UIWindowSceneDelegate)
@property(nonatomic,strong) UIWindow *window;
@end
@implementation PocketScene
- (void)scene:(UIScene *)scene willConnectToSession:(UISceneSession *)session options:(UISceneConnectionOptions *)options {
    self.window=[[UIWindow alloc] initWithWindowScene:(UIWindowScene*)scene];
    self.window.rootViewController=[PocketController new];
    [self.window makeKeyAndVisible];
}
@end
@interface PocketApp : UIResponder SDK_PROTOCOLS(UIApplicationDelegate) @end
@implementation PocketApp
- (BOOL)application:(UIApplication *)application didFinishLaunchingWithOptions:(NSDictionary *)options {return YES;}
@end
int main(int argc,char **argv){
    @autoreleasepool {return UIApplicationMain(argc,argv,nil,@"PocketApp");}
}
