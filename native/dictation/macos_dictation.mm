#import <AppKit/AppKit.h>
#import <ApplicationServices/ApplicationServices.h>
#import <CoreGraphics/CoreGraphics.h>
#import <Foundation/Foundation.h>
#import <CoreFoundation/CoreFoundation.h>
#import <Carbon/Carbon.h>
#import <unistd.h>

typedef void (*PDCallback)(void *context);

@interface PDDictation : NSObject <NSMenuItemValidation>
@property(nonatomic) void *context;
@property(nonatomic) PDCallback pressed;
@property(nonatomic) PDCallback released;
@property(nonatomic) PDCallback openWindow;
@property(nonatomic) PDCallback toggleEnabled;
@property(nonatomic) PDCallback exitApplication;
@property(nonatomic) NSStatusItem *statusItem;
@property(nonatomic) NSMenuItem *toggleItem;
@property(nonatomic) NSMenuItem *statusItemText;
@property(nonatomic) NSPanel *overlay;
@property(nonatomic) CFMachPortRef eventTap;
@property(nonatomic) CFRunLoopSourceRef eventSource;
@property(nonatomic) NSTimer *keyStateTimer;
@property(nonatomic) EventHotKeyRef registeredHotkey;
@property(nonatomic) EventHandlerRef hotkeyHandler;
@property(nonatomic) CGKeyCode keyCode;
@property(nonatomic) CGEventFlags requiredFlags;
@property(nonatomic) BOOL enabled;
@property(nonatomic) BOOL keyHeld;
@property(nonatomic) BOOL overlayVisible;
@property(nonatomic) NSString *status;
@end

static OSStatus PDHandleHotkey(EventHandlerCallRef next, EventRef event, void *userInfo) {
    PDDictation *owner = (__bridge PDDictation *)userInfo;
    EventHotKeyID identifier = { 'PDPT', 1 };
    EventHotKeyID received = { 0, 0 };
    GetEventParameter(event, kEventParamDirectObject, typeEventHotKeyID, NULL, sizeof(received), NULL, &received);
    if (received.signature == identifier.signature && received.id == identifier.id && owner.enabled && !owner.keyHeld) {
        owner.keyHeld = YES;
        if (owner.pressed) owner.pressed(owner.context);
    }
    return noErr;
}

static CGEventRef PDHandleEvent(CGEventTapProxy proxy, CGEventType type, CGEventRef event, void *userInfo) {
    PDDictation *owner = (__bridge PDDictation *)userInfo;
    if (type == kCGEventTapDisabledByTimeout || type == kCGEventTapDisabledByUserInput) {
        if (owner.eventTap) CGEventTapEnable(owner.eventTap, true);
        return event;
    }

    if (type == kCGEventKeyDown || type == kCGEventKeyUp || type == kCGEventFlagsChanged) {
        CGKeyCode key = (CGKeyCode)CGEventGetIntegerValueField(event, kCGKeyboardEventKeycode);
        CGEventFlags flags = CGEventGetFlags(event);
        BOOL up = owner.keyHeld && ((type == kCGEventKeyUp && key == owner.keyCode) ||
            ((flags & owner.requiredFlags) != owner.requiredFlags));
        if (up) {
            owner.keyHeld = NO;
            if (owner.released) owner.released(owner.context);
        }
    }
    return event;
}

@implementation PDDictation

- (instancetype)initWithContext:(void *)context pressed:(PDCallback)pressed released:(PDCallback)released
                           open:(PDCallback)open toggle:(PDCallback)toggle exit:(PDCallback)exit {
    if ((self = [super init])) {
        _context = context;
        _pressed = pressed;
        _released = released;
        _openWindow = open;
        _toggleEnabled = toggle;
        _exitApplication = exit;
        _enabled = YES;
        _status = @"Starting";

        [NSWorkspace.sharedWorkspace.notificationCenter addObserver:self
            selector:@selector(stopForSystemTransition:) name:NSWorkspaceWillSleepNotification object:nil];
        [NSDistributedNotificationCenter.defaultCenter addObserver:self
            selector:@selector(stopForSystemTransition:) name:@"com.apple.screenIsLocked" object:nil];

        EventTypeSpec hotkeyEvent = { kEventClassKeyboard, kEventHotKeyPressed };
        InstallApplicationEventHandler(&PDHandleHotkey, 1, &hotkeyEvent, (__bridge void *)self, &_hotkeyHandler);

        _statusItem = [[NSStatusBar systemStatusBar] statusItemWithLength:NSSquareStatusItemLength];
        _statusItem.button.title = @"P";
        _statusItem.button.toolTip = @"ParakeetDrop — Push-to-Talk";
        NSMenu *menu = [[NSMenu alloc] initWithTitle:@"ParakeetDrop"];
        NSMenuItem *openItem = [[NSMenuItem alloc] initWithTitle:@"Open ParakeetDrop" action:@selector(open:) keyEquivalent:@""];
        openItem.target = self;
        [menu addItem:openItem];
        _toggleItem = [[NSMenuItem alloc] initWithTitle:@"Disable Dictation" action:@selector(toggle:) keyEquivalent:@""];
        _toggleItem.target = self;
        [menu addItem:_toggleItem];
        [menu addItem:[NSMenuItem separatorItem]];
        _statusItemText = [[NSMenuItem alloc] initWithTitle:_status action:nil keyEquivalent:@""];
        _statusItemText.enabled = NO;
        [menu addItem:_statusItemText];
        [menu addItem:[NSMenuItem separatorItem]];
        NSMenuItem *exitItem = [[NSMenuItem alloc] initWithTitle:@"Exit" action:@selector(exit:) keyEquivalent:@""];
        exitItem.target = self;
        [menu addItem:exitItem];
        _statusItem.menu = menu;

        NSRect frame = NSMakeRect(0, 0, 230, 46);
        _overlay = [[NSPanel alloc] initWithContentRect:frame
            styleMask:NSWindowStyleMaskBorderless | NSWindowStyleMaskNonactivatingPanel
            backing:NSBackingStoreBuffered defer:NO];
        _overlay.level = NSStatusWindowLevel;
        _overlay.opaque = NO;
        _overlay.backgroundColor = [NSColor clearColor];
        _overlay.ignoresMouseEvents = YES;
        _overlay.hasShadow = YES;
        _overlay.hidesOnDeactivate = NO;
        _overlay.collectionBehavior = NSWindowCollectionBehaviorCanJoinAllSpaces | NSWindowCollectionBehaviorFullScreenAuxiliary;
        NSView *pill = [[NSView alloc] initWithFrame:frame];
        pill.wantsLayer = YES;
        pill.layer.backgroundColor = [[NSColor colorWithRed:0.16 green:0.12 blue:0.14 alpha:0.96] CGColor];
        pill.layer.cornerRadius = 12;
        NSTextField *label = [NSTextField labelWithString:@"●  Recording…"];
        label.frame = NSMakeRect(18, 13, 194, 20);
        label.textColor = [NSColor whiteColor];
        label.font = [NSFont systemFontOfSize:14 weight:NSFontWeightSemibold];
        [pill addSubview:label];
        _overlay.contentView = pill;

        AXIsProcessTrustedWithOptions((__bridge CFDictionaryRef)@{(__bridge NSString *)kAXTrustedCheckOptionPrompt: @YES});
    }
    return self;
}

- (void)dealloc {
    [self stopCapture];
    if (_keyStateTimer) [_keyStateTimer invalidate];
    if (_overlayVisible) [_overlay orderOut:nil];
    if (_statusItem) [[NSStatusBar systemStatusBar] removeStatusItem:_statusItem];
    if (_hotkeyHandler) RemoveEventHandler(_hotkeyHandler);
    [NSWorkspace.sharedWorkspace.notificationCenter removeObserver:self];
    [NSDistributedNotificationCenter.defaultCenter removeObserver:self];
}

- (NSInteger)configureKeyCode:(uint16_t)key modifiers:(uint32_t)modifiers enabled:(BOOL)enabled {
    _enabled = enabled;
    _toggleItem.title = enabled ? @"Disable Dictation" : @"Enable Dictation";
    _keyCode = key;
    _requiredFlags = 0;
    if (modifiers & 1) _requiredFlags |= kCGEventFlagMaskAlternate;
    if (modifiers & 2) _requiredFlags |= kCGEventFlagMaskControl;
    if (modifiers & 4) _requiredFlags |= kCGEventFlagMaskShift;
    if (!enabled) { [self stopCapture]; return YES; }
    [self unregisterHotkey];
    EventHotKeyID identifier = { 'PDPT', 1 };
    EventHotKeyRef hotkey = NULL;
    UInt32 carbonModifiers = 0;
    if (modifiers & 1) carbonModifiers |= optionKey;
    if (modifiers & 2) carbonModifiers |= controlKey;
    if (modifiers & 4) carbonModifiers |= shiftKey;
    OSStatus hotkeyStatus = RegisterEventHotKey(key, carbonModifiers, identifier, GetApplicationEventTarget(), 0, &hotkey);
    if (hotkeyStatus != noErr) {
        _status = @"That shortcut is already in use. Choose another shortcut.";
        _statusItemText.title = _status;
        return -1;
    }
    _registeredHotkey = hotkey;

    __weak PDDictation *weakSelf = self;
    if (!_eventTap) {
        _eventTap = CGEventTapCreate(kCGSessionEventTap, kCGHeadInsertEventTap,
            kCGEventTapOptionListenOnly,
            CGEventMaskBit(kCGEventKeyUp) | CGEventMaskBit(kCGEventFlagsChanged),
            PDHandleEvent, (__bridge void *)self);
        if (!_eventTap) {
            [self unregisterHotkey];
            _status = @"Allow Accessibility and Input Monitoring in System Settings.";
            _statusItemText.title = _status;
            _statusItem.button.toolTip = [NSString stringWithFormat:@"ParakeetDrop — %@", _status];
            return -2;
        }
        _eventSource = CFMachPortCreateRunLoopSource(kCFAllocatorDefault, _eventTap, 0);
        CFRunLoopAddSource(CFRunLoopGetMain(), _eventSource, kCFRunLoopCommonModes);
        _keyStateTimer = [NSTimer scheduledTimerWithTimeInterval:0.25 repeats:YES block:^(NSTimer *timer) {
            PDDictation *strongSelf = weakSelf;
            if (!strongSelf || !strongSelf.keyHeld) return;
            CGEventFlags flags = CGEventSourceFlagsState(kCGEventSourceStateCombinedSessionState);
            BOOL keyDown = CGEventSourceKeyState(kCGEventSourceStateCombinedSessionState, strongSelf.keyCode);
            if (!keyDown || (flags & strongSelf.requiredFlags) != strongSelf.requiredFlags) {
                strongSelf.keyHeld = NO;
                if (strongSelf.released) strongSelf.released(strongSelf.context);
            }
        }];
    }
    CGEventTapEnable(_eventTap, true);
    if (!CGEventTapIsEnabled(_eventTap)) {
        [self unregisterHotkey];
        _status = @"Allow ParakeetDrop in System Settings → Privacy & Security → Input Monitoring.";
        _statusItemText.title = _status;
        _statusItem.button.toolTip = [NSString stringWithFormat:@"ParakeetDrop — %@", _status];
        return -2;
    }
    return YES;
}

- (void)stopCapture {
    if (_keyHeld) {
        _keyHeld = NO;
        if (_released) _released(_context);
    }
    if (_eventSource) { CFRunLoopRemoveSource(CFRunLoopGetMain(), _eventSource, kCFRunLoopCommonModes); CFRelease(_eventSource); _eventSource = NULL; }
    if (_eventTap) { CFMachPortInvalidate(_eventTap); CFRelease(_eventTap); _eventTap = NULL; }
    if (_keyStateTimer) { [_keyStateTimer invalidate]; _keyStateTimer = nil; }
    [self unregisterHotkey];
}

- (void)unregisterHotkey {
    if (_registeredHotkey) { UnregisterEventHotKey(_registeredHotkey); _registeredHotkey = NULL; }
}

- (void)stopForSystemTransition:(NSNotification *)notification {
    if (!_keyHeld) return;
    _keyHeld = NO;
    if (_released) _released(_context);
}

- (void)setStatus:(NSString *)status recording:(BOOL)recording enabled:(BOOL)enabled {
    _status = status ?: @"Ready";
    _statusItemText.title = _status;
    _statusItem.button.toolTip = [NSString stringWithFormat:@"ParakeetDrop — %@", _status];
    _toggleItem.title = enabled ? @"Disable Dictation" : @"Enable Dictation";
    if (recording && !_overlayVisible) {
        NSScreen *screen = NSScreen.mainScreen;
        NSRect visible = screen.visibleFrame;
        [_overlay setFrameOrigin:NSMakePoint(NSMidX(visible) - 115, NSMaxY(visible) - 70)];
        [_overlay orderFrontRegardless];
        _overlayVisible = YES;
    } else if (!recording && _overlayVisible) {
        [_overlay orderOut:nil];
        _overlayVisible = NO;
    }
}

- (void)open:(id)sender { if (_openWindow) _openWindow(_context); }
- (void)toggle:(id)sender { if (_toggleEnabled) _toggleEnabled(_context); }
- (void)exit:(id)sender { if (_exitApplication) _exitApplication(_context); }
@end

typedef struct {
    AXUIElementRef app;
    AXUIElementRef window;
    AXUIElementRef element;
    pid_t pid;
} PDTarget;

static BOOL PDGet(AXUIElementRef element, CFStringRef name, CFTypeRef *value) {
    return AXUIElementCopyAttributeValue(element, name, value) == kAXErrorSuccess && *value != NULL;
}

static BOOL PDTargetIsCurrent(PDTarget *target) {
    if (!target || !AXIsProcessTrusted()) return NO;
    NSRunningApplication *front = NSWorkspace.sharedWorkspace.frontmostApplication;
    if (!front || front.processIdentifier != target->pid) return NO;
    CFTypeRef focused = NULL, window = NULL, role = NULL, subrole = NULL, enabled = NULL;
    BOOL valid = PDGet(target->app, kAXFocusedUIElementAttribute, &focused) &&
        CFEqual(focused, target->element) && PDGet(target->app, kAXFocusedWindowAttribute, &window) &&
        CFEqual(window, target->window) && PDGet(target->element, kAXRoleAttribute, &role) &&
        PDGet(target->element, kAXEnabledAttribute, &enabled) && CFEqual(enabled, kCFBooleanTrue);
    if (valid && PDGet(target->element, kAXSubroleAttribute, &subrole) && CFEqual(subrole, kAXSecureTextFieldSubrole)) valid = NO;
    if (valid) {
        BOOL editableRole = CFEqual(role, kAXTextFieldRole) || CFEqual(role, kAXTextAreaRole) ||
            CFEqual(role, (__bridge CFStringRef)@"AXWebArea");
        Boolean settable = false;
        valid = editableRole && AXUIElementIsAttributeSettable(target->element, kAXValueAttribute, &settable) == kAXErrorSuccess && settable;
    }
    if (focused) CFRelease(focused);
    if (window) CFRelease(window);
    if (role) CFRelease(role);
    if (subrole) CFRelease(subrole);
    if (enabled) CFRelease(enabled);
    return valid;
}

extern "C" void *pd_dictation_create(void *context, PDCallback pressed, PDCallback released,
    PDCallback open, PDCallback toggle, PDCallback exit) {
    @autoreleasepool {
        PDDictation *value = [[PDDictation alloc] initWithContext:context pressed:pressed released:released open:open toggle:toggle exit:exit];
        return (__bridge_retained void *)value;
    }
}

extern "C" int pd_dictation_configure(void *handle, uint16_t key, uint32_t modifiers, int enabled) {
    @autoreleasepool { return (int)[(__bridge PDDictation *)handle configureKeyCode:key modifiers:modifiers enabled:enabled]; }
}

extern "C" void pd_dictation_set_state(void *handle, const char *status, int recording, int enabled) {
    @autoreleasepool {
        NSString *text = status ? [NSString stringWithUTF8String:status] : @"Ready";
        [(__bridge PDDictation *)handle setStatus:text recording:recording enabled:enabled];
    }
}

extern "C" void pd_dictation_dispose(void *handle) { if (handle) CFBridgingRelease(handle); }

extern "C" void *pd_target_capture(void) {
    @autoreleasepool {
        if (!AXIsProcessTrusted()) return NULL;
        NSRunningApplication *front = NSWorkspace.sharedWorkspace.frontmostApplication;
        if (!front || front.processIdentifier == getpid()) return NULL;
        AXUIElementRef app = AXUIElementCreateApplication(front.processIdentifier);
        CFTypeRef element = NULL, window = NULL;
        if (!PDGet(app, kAXFocusedUIElementAttribute, &element) || !PDGet(app, kAXFocusedWindowAttribute, &window)) {
            if (element) CFRelease(element); if (window) CFRelease(window); CFRelease(app); return NULL;
        }
        PDTarget *target = (PDTarget *)calloc(1, sizeof(PDTarget));
        target->app = app; target->element = (AXUIElementRef)element; target->window = (AXUIElementRef)window; target->pid = front.processIdentifier;
        if (!PDTargetIsCurrent(target)) { CFRelease(target->app); CFRelease(target->element); CFRelease(target->window); free(target); return NULL; }
        return target;
    }
}

extern "C" int pd_target_insert(void *handle, const uint16_t *text, size_t length) {
    @autoreleasepool {
        PDTarget *target = (PDTarget *)handle;
        if (!PDTargetIsCurrent(target) || !text || length == 0) return 0;
        size_t i = 0;
        while (i < length) {
            if (text[i] == '\r' || text[i] == '\n') {
                if (text[i] == '\r' && i + 1 < length && text[i + 1] == '\n') i++;
                CGEventRef down = CGEventCreateKeyboardEvent(NULL, 36, true);
                CGEventRef up = CGEventCreateKeyboardEvent(NULL, 36, false);
                if (!down || !up) { if (down) CFRelease(down); if (up) CFRelease(up); return -1; }
                CGEventPostToPid(target->pid, down); CGEventPostToPid(target->pid, up); CFRelease(down); CFRelease(up); i++;
                continue;
            }
            size_t count = MIN((size_t)20, length - i);
            while (count > 1 && i + count < length && text[i + count - 1] >= 0xD800 && text[i + count - 1] <= 0xDBFF) count--;
            CGEventRef down = CGEventCreateKeyboardEvent(NULL, 0, true);
            CGEventRef up = CGEventCreateKeyboardEvent(NULL, 0, false);
            if (!down || !up) { if (down) CFRelease(down); if (up) CFRelease(up); return -1; }
            CGEventKeyboardSetUnicodeString(down, count, text + i);
            CGEventKeyboardSetUnicodeString(up, count, text + i);
            CGEventPostToPid(target->pid, down); CGEventPostToPid(target->pid, up);
            CFRelease(down); CFRelease(up); i += count;
        }
        return 1;
    }
}

extern "C" void pd_target_dispose(void *handle) {
    if (!handle) return;
    PDTarget *target = (PDTarget *)handle;
    CFRelease(target->app); CFRelease(target->window); CFRelease(target->element); free(target);
}
