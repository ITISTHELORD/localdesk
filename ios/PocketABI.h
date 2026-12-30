// Public Objective-C declarations used only for the cross build.
// A normal Apple SDK build uses UIKit and WebKit directly in main.m.
typedef __UINTPTR_TYPE__ NSUInteger;
typedef __INTPTR_TYPE__ NSInteger;
typedef _Bool BOOL;
typedef double CGFloat;
typedef struct CGPoint {CGFloat x,y;} CGPoint;
typedef struct CGSize {CGFloat width,height;} CGSize;
typedef struct CGRect {CGPoint origin;CGSize size;} CGRect;
typedef struct UIEdgeInsets {CGFloat top,left,bottom,right;} UIEdgeInsets;
static inline CGRect CGRectMake(double x,double y,double w,double h){return (CGRect){{x,y},{w,h}};}
#define nil ((id)0)
#define YES ((_Bool)1)
#define NO ((_Bool)0)
#define UIButtonTypeSystem 1
#define UIControlEventTouchUpInside (1UL << 6)
#define NSTextAlignmentCenter 1
#define UIKeyboardTypeURL 3
#define UITextAutocapitalizationTypeNone 0
#define UITextAutocorrectionTypeNo 1
#define UIAlertControllerStyleAlert 1
#define UIAlertActionStyleDefault 0
#define UIAlertActionStyleCancel 1
#define NSURLRequestReloadIgnoringLocalCacheData 1
#define WKNavigationActionPolicyAllow 1
#define WKNavigationActionPolicyCancel 0
#define UIUserInterfaceStyleDark 2
#define UIStatusBarStyleLightContent 1
typedef NSInteger WKNavigationActionPolicy;
typedef NSInteger UIStatusBarStyle;
@class NSString, NSData, NSDictionary, NSURL, NSError, NSCharacterSet, UIColor, UIFont, UIWindow, UIWindowScene, UIScene, UISceneSession, UISceneConnectionOptions, WKNavigation, WKFrameInfo, UIApplication, WKWebsiteDataStore;
__attribute__((objc_root_class))
@interface NSObject
+ (instancetype)alloc;
+ (instancetype)new;
- (instancetype)init;
@end
@interface NSString : NSObject
@property(readonly) NSUInteger length;
@property(readonly) NSString *lowercaseString;
+ (instancetype)stringWithFormat:(NSString*)format,...;
- (BOOL)isEqualToString:(NSString*)s;
- (BOOL)hasPrefix:(NSString*)s;
- (BOOL)hasSuffix:(NSString*)s;
- (NSString*)stringByTrimmingCharactersInSet:(NSCharacterSet*)set;
@end
@interface NSCharacterSet : NSObject
+ (NSCharacterSet*)whitespaceAndNewlineCharacterSet;
@end
@interface NSUserDefaults : NSObject
+ (instancetype)standardUserDefaults;
- (void)setObject:(id)value forKey:(NSString*)key;
- (NSString*)stringForKey:(NSString*)key;
@end
@interface NSURL : NSObject
+ (instancetype)URLWithString:(NSString*)s;
@property(readonly) NSString *host,*absoluteString;
@end
@interface NSURLRequest : NSObject
@property(readonly) NSURL *URL;
+ (instancetype)requestWithURL:(NSURL*)url cachePolicy:(NSUInteger)p timeoutInterval:(double)n;
@end
@interface UIResponder : NSObject @end
@interface UIView : UIResponder
- (instancetype)initWithFrame:(CGRect)frame;
- (void)addSubview:(UIView*)view;
- (void)setNeedsLayout;
@property CGRect frame;
@property(readonly) CGRect bounds;
@property(readonly) UIEdgeInsets safeAreaInsets;
@property(getter=isHidden) BOOL hidden;
@property(strong) UIColor *backgroundColor,*tintColor;
@end
@interface UIColor : NSObject
+ (instancetype)colorWithRed:(CGFloat)r green:(CGFloat)g blue:(CGFloat)b alpha:(CGFloat)a;
@end
@interface UIFont : NSObject
+ (UIFont*)systemFontOfSize:(CGFloat)size;
+ (UIFont*)boldSystemFontOfSize:(CGFloat)size;
@end
@interface UILabel : UIView
@property(copy) NSString *text;
@property(strong) UIColor *textColor;
@property(strong) UIFont *font;
@property NSInteger numberOfLines,textAlignment;
@end
@interface UIControl : UIView
- (void)addTarget:(id)t action:(SEL)a forControlEvents:(NSUInteger)e;
@end
@interface UIButton : UIControl
+ (instancetype)buttonWithType:(NSInteger)t;
- (void)setTitle:(NSString*)s forState:(NSUInteger)n;
@end
@interface UITextField : UIControl
@property(copy) NSString *text,*placeholder;
@property NSInteger autocapitalizationType,autocorrectionType,keyboardType;
@end
@interface NSArray<__covariant ObjectType> : NSObject
@property(readonly) ObjectType firstObject;
@end
@interface UIViewController : UIResponder
@property(strong) UIView *view;
@property(readonly) UIViewController *presentedViewController;
@property NSInteger overrideUserInterfaceStyle;
- (void)viewDidLoad;
- (void)viewDidLayoutSubviews;
- (void)viewDidAppear:(BOOL)animated;
- (void)presentViewController:(UIViewController*)dest animated:(BOOL)b completion:(void(^)(void))block;
@end
@interface UIWindow : UIView
- (instancetype)initWithWindowScene:(UIWindowScene*)scene;
@property(strong) UIViewController *rootViewController;
- (void)makeKeyAndVisible;
@end
@interface UIAlertAction : NSObject
+ (instancetype)actionWithTitle:(NSString*)s style:(NSInteger)style handler:(void(^)(UIAlertAction*))handler;
@end
@interface UIAlertController : UIViewController
+ (instancetype)alertControllerWithTitle:(NSString*)title message:(NSString*)message preferredStyle:(NSInteger)style;
- (void)addAction:(UIAlertAction*)a;
- (void)addTextFieldWithConfigurationHandler:(void(^)(UITextField*))block;
@property(readonly) NSArray<UITextField*> *textFields;
@end
@interface WKWebViewConfiguration:NSObject
@property(copy) NSString *applicationNameForUserAgent;
@property(strong) WKWebsiteDataStore *websiteDataStore;
@end
@interface WKWebsiteDataStore:NSObject
+ (instancetype)defaultDataStore;
@end
@interface WKWebView : UIView
- (instancetype)initWithFrame:(CGRect)r configuration:(WKWebViewConfiguration*)c;
@property(weak) id navigationDelegate,UIDelegate;
@property(readonly) NSURL *URL;
- (WKNavigation*)loadRequest:(NSURLRequest*)r;
- (void)stopLoading;
@end
@interface WKNavigationAction:NSObject
@property(readonly) NSURLRequest *request;
@end
@interface NSError:NSObject
@property(readonly) NSInteger code;
@end
@protocol UIApplicationDelegate @end
@protocol UIWindowSceneDelegate @end
@protocol WKNavigationDelegate @end
@protocol WKUIDelegate @end
extern int UIApplicationMain(int, char **, NSString*,NSString*);
