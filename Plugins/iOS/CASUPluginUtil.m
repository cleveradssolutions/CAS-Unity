//
//  CASUPluginUtil.m
//  CASUnityPlugin
//
//  Copyright © 2025 CleverAdsSolutions LTD, CAS.AI. All rights reserved.
//

#import <AVFoundation/AVFoundation.h>
#import "CASUPluginUtil.h"

#if __has_include("UnityInternalInterface.h")
// Unity 6.6 move header to root.
#import "UnityInternalInterface.h"
#elif __has_include("Unity/UnityInternalInterface.h")
// Unity 6.5 replaced int with bool in UnityIsPaused and UnityUpdateMuteState functions.
#import "Unity/UnityInternalInterface.h"
#elif __has_include("Unity/UnityInterface.h")
// Unity 6.0 header
#import "Unity/UnityInterface.h"
#else
extern int UnityIsPaused(void);
extern void UnityPause(int pause);
extern void UnityUpdateMuteState(int mute);
extern UIViewController *UnityGetGLViewController(void);
extern UIWindow *UnityGetMainWindow(void);
#endif

@interface CASUPluginUtil ()
@property (nonatomic, strong) NSMutableDictionary *internalReferences;

@end

@implementation CASUPluginUtil{
}

+ (instancetype)sharedInstance {
    static CASUPluginUtil *sharedInstance;
    static dispatch_once_t onceToken;

    dispatch_once(&onceToken, ^{
        sharedInstance = [[self alloc] init];
    });
    return sharedInstance;
}

- (id)init {
    self = [super init];

    if (self) {
        _internalReferences = [[NSMutableDictionary alloc] init];
    }

    return self;
}

- (void)saveObject:(id)obj withKey:(NSString *)key {
    self->_internalReferences[key] = obj;
}

- (void)removeObjectWithKey:(NSString *)key {
    [self->_internalReferences removeObjectForKey:key];
}

static BOOL _pauseOnBackground = YES;

+ (BOOL)pauseOnBackground {
    return _pauseOnBackground;
}

+ (void)setPauseOnBackground:(BOOL)pause {
    _pauseOnBackground = pause;
}

+ (UIWindow *)unityWindow {
    //return UnityGetGLViewController() ? : UnityGetMainWindow().rootViewController;
    id<UIApplicationDelegate> appDelegate = [UIApplication sharedApplication].delegate;
    return appDelegate.window;
}

+ (void)onAdsWillPressent {
    if ([CASUPluginUtil pauseOnBackground]) {
        UnityPause(YES);
    }
}

+ (void)onAdsDidClosed {
    if (UnityIsPaused()) {
        UnityPause(NO);
    }
    
    // Unity not support change active of [AVAudioSession sharedInstance]
    // After that audio session can be restored by
    // UnitySetAudioSessionActive(YES);
    // but any AudioSources that are already playing will be stoped.
    
    // need to do this with delay because FMOD restarts audio in AVAudioSessionInterruptionNotification handler
    [CASUPluginUtil.sharedInstance performSelector:@selector(updateUnityAudioOutput) withObject:nil afterDelay:0.1];
}

- (void)updateUnityAudioOutput {
    if ([[AVAudioSession sharedInstance] outputVolume] > 0.0f) {
        UnityUpdateMuteState(0);
    }
}

@end
