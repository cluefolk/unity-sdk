using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace CluefolkSDK {
/// <summary>Only ProjectId is required. The widget is built into the native
/// SDKs. The logo is the game's app icon unless LogoResource names an Android
/// drawable/mipmap or an iOS bundle image (the same name on both, or set it per
/// platform).</summary>
public sealed class CluefolkOptions {
  public string ProjectId;
  public string ApiUrl = "https://cluefolk.com";
  public string LogoResource;
}

/// <summary>A failure reported by the native SDK for an asynchronous call.</summary>
public sealed class CluefolkException : InvalidOperationException {
  public string Code { get; }

  internal CluefolkException(string code) : base(code) { Code = code; }
}

/// <summary>Support runs in Android and iOS players. In the Editor and on
/// other platforms (desktop players included) the API does not throw for the
/// missing native SDK: Initialize logs once and reports ready, other calls log
/// once and do nothing, and GetUnreadCountAsync returns 0. Argument and
/// call-order checks are the same everywhere.</summary>
public static class Cluefolk {
  public const int BridgeProtocolVersion = 3;
  /// <summary>The package version; Android builds use the native SDK of the same version.</summary>
  public const string Version = "0.4.1";
  /// <summary>Native events as (type, JSON payload): ready, opened, closed,
  /// unreadChanged, conversationCreated, conversationStatusChanged
  /// ({"conversationId":"...","status":"new|active|awaiting_confirmation|resolved"}),
  /// messageSent, error. An error payload is {"code":"..."}.</summary>
  public static event Action<string, string> Event = delegate {};
  private static readonly Dictionary<string, TaskCompletionSource<string>>
      Pending = new Dictionary<string, TaskCompletionSource<string>>();
  private static Func<Task<string>> identityProvider;
  private static CancellationTokenSource identityCancellation =
      new CancellationTokenSource();
  private enum Initialization { Idle, Starting, Ready }
  private static Initialization initialization;
  private static GameObject dispatcher;
  public static bool IsReady => initialization == Initialization.Ready;
  private static int unityThread;

  public static void Initialize(CluefolkOptions options) {
    if (initialization != Initialization.Idle)
      throw new InvalidOperationException("Cluefolk is already initialized.");
    if (options == null || string.IsNullOrWhiteSpace(options.ProjectId))
      throw new ArgumentException("Project is required.");
    ValidateOrigin(options.ApiUrl);
    if (options.LogoResource != null && (options.LogoResource.Length > 128 || options.LogoResource.IndexOfAny(new[] {'/', '\\'}) >= 0))
      throw new ArgumentException("LogoResource must be a resource name.");
    var receiver = new GameObject("CluefolkDispatcher-" + Guid.NewGuid().ToString("N"));
    dispatcher = receiver;
    initialization = Initialization.Starting;
    unityThread = System.Threading.Thread.CurrentThread.ManagedThreadId;
    try {
      UnityEngine.Object.DontDestroyOnLoad(receiver);
      receiver.AddComponent<CluefolkDispatcher>();
#if UNITY_IOS && !UNITY_EDITOR
      NativeInitialize(options.ProjectId, options.ApiUrl, options.LogoResource ?? "",
                       receiver.name);
#elif UNITY_ANDROID && !UNITY_EDITOR
      Android("initialize", options.ProjectId, options.ApiUrl, options.LogoResource ?? "",
              receiver.name);
#else
      // The stub dispatcher reports ready on its first frame.
      Debug.Log("Cluefolk runs in Android and iOS players. Here the API does " +
                "nothing and the support screen does not open; build to a " +
                "device or simulator.");
#endif
    } catch {
      ResetInitialization();
      throw;
    }
  }
  private static void ResetInitialization() {
    var previous = dispatcher;
    dispatcher = null;
    initialization = Initialization.Idle;
    identityProvider = null;
    CancelIdentityRequest();
    if (previous != null)
      UnityEngine.Object.Destroy(previous);
  }
  internal static bool IsCurrentDispatcher(GameObject receiver) =>
      dispatcher != null && dispatcher == receiver;

  /// <summary>Optional. Support works anonymously without a game identity.
  /// When support opens while the player is anonymous, the SDK asks the
  /// provider once for a fresh identity JWT from the game backend and links
  /// the account; if it throws, returns an empty token or takes longer than
  /// 15 seconds, the player stays anonymous and Event reports error code
  /// IDENTITY_UNAVAILABLE. Passing null removes it.</summary>
  public static void SetIdentityTokenProvider(Func<Task<string>> provider) {
    Check(requireReady: false);
    CancelIdentityRequest();
    identityProvider = provider;
    // The native SDK asks for a token only while a provider exists, so games
    // without one never report IDENTITY_UNAVAILABLE. null removes it.
#if UNITY_IOS && !UNITY_EDITOR
    NativeSetIdentityProvider(provider != null ? 1 : 0);
#elif UNITY_ANDROID && !UNITY_EDITOR
    Android("setIdentityProvider", provider != null);
#else
    Unsupported(nameof(SetIdentityTokenProvider));
#endif
  }
  /// <summary>Optional. Links support to the game account after game login;
  /// the server merges this install's anonymous conversations into it unless
  /// SetPlayerId named another player. Completes at once when the player is
  /// already verified as the same account; a failure keeps the current
  /// session.</summary>
  public static async Task LoginWithIdentityAsync(string identityJwt) {
    Check();
    if (string.IsNullOrWhiteSpace(identityJwt))
      throw new ArgumentException(
          "An identity JWT from game login is required.");
    // The native SDK owns the account switch and reports its outcome after
    // all required requests finish.
    CancelIdentityRequest();
#if UNITY_IOS && !UNITY_EDITOR
    await Request(id => NativeLogin(identityJwt, id));
#elif UNITY_ANDROID && !UNITY_EDITOR
    await Request(id => Android("login", identityJwt, id));
#else
    Unsupported(nameof(LoginWithIdentityAsync));
    await Task.CompletedTask;
#endif
  }
  /// <summary>Opens the support home screen.</summary>
  public static void Open() {
    Check();
#if UNITY_IOS && !UNITY_EDITOR
    NativeOpen();
#elif UNITY_ANDROID && !UNITY_EDITOR
    Android("open");
#else
    Unsupported(nameof(Open));
#endif
  }
  /// <summary>Opens the player's chat: the active conversation, or a new
  /// message when there is none. category, a conversation category key of
  /// the project, preselects the category of a new conversation and is
  /// ignored while one is active. message (up to 2000 characters) prefills
  /// the composer when it is empty. null or "" means none.</summary>
  public static void OpenChat(string category = null, string message = null) {
    Check();
    category = category ?? "";
    message = message ?? "";
    if (category.Length > 0 && !AppearanceValidation.IsCategoryKey(category))
      throw new ArgumentException("The category must be a conversation category key.",
                                  nameof(category));
    if (message.Length > 2000)
      throw new ArgumentException("The message is limited to 2000 characters.",
                                  nameof(message));
#if UNITY_IOS && !UNITY_EDITOR
    NativeOpenChat(category, message);
#elif UNITY_ANDROID && !UNITY_EDITOR
    Android("openChat", category, message);
#else
    Unsupported(nameof(OpenChat));
#endif
  }
  public static void SetLanguage(string language) {
    Check(requireReady: false);
    if (language == null || language.Length > 64 ||
        !System.Text.RegularExpressions.Regex.IsMatch(language, "^[A-Za-z]{2,8}(-[A-Za-z0-9]{1,8})*$"))
      throw new ArgumentException("Invalid language tag.");
#if UNITY_IOS && !UNITY_EDITOR
    NativeLanguage(language);
#elif UNITY_ANDROID && !UNITY_EDITOR
    Android("language", language);
#else
    Unsupported(nameof(SetLanguage));
#endif
  }
  /// <summary>Optional. The game's own player ID (for example its user ID).
  /// Staff see it on an anonymous player's conversations marked unverified;
  /// verified players are unaffected. Trimmed; null or empty clears it. A
  /// value over 256 characters or with CR, LF or NUL is ignored and Event
  /// reports error INVALID_ARGUMENT. Kept until Logout(); may be set before
  /// the ready event.</summary>
  public static void SetPlayerId(string playerId) {
    Check(requireReady: false);
#if UNITY_IOS && !UNITY_EDITOR
    NativeSetPlayerId(playerId ?? "");
#elif UNITY_ANDROID && !UNITY_EDITOR
    Android("playerId", playerId ?? "");
#else
    Unsupported(nameof(SetPlayerId));
#endif
  }
  /// <summary>Passes a push notification's data. A Cluefolk notification
  /// updates the unread count; with opened (the player tapped it) it also
  /// opens the chat. Returns false for notifications that are not from
  /// Cluefolk, and always where there is no native SDK.</summary>
  public static bool HandlePush(Dictionary<string, string> data, bool opened = false) {
    Check(requireReady: false);
    if (data == null) throw new ArgumentNullException(nameof(data));
    string json = Json(data);
#if UNITY_IOS && !UNITY_EDITOR
    return NativePush(json, opened ? 1 : 0) != 0;
#elif UNITY_ANDROID && !UNITY_EDITOR
    using (var bridge = new AndroidJavaClass("com.cluefolk.sdk.UnityBridge"))
      return bridge.CallStatic<bool>("handlePush", json, opened);
#else
    GC.KeepAlive(json); GC.KeepAlive(opened);
    Unsupported(nameof(HandlePush));
    return false;
#endif
  }
  public static void Close() {
    Check();
#if UNITY_IOS && !UNITY_EDITOR
    NativeClose();
#elif UNITY_ANDROID && !UNITY_EDITOR
    Android("close");
#else
    Unsupported(nameof(Close));
#endif
  }
  public static void Logout() {
    Check();
    CancelIdentityRequest();
    CancelPending();
#if UNITY_IOS && !UNITY_EDITOR
    NativeLogout();
#elif UNITY_ANDROID && !UNITY_EDITOR
    Android("logout");
#else
    Unsupported(nameof(Logout));
#endif
  }
  /// <summary>The widget theme built with Appearance.Builder, usually from the
  /// file shipped with the build; it also decides how the support screen turns.
  /// Applies on the next Open(); null restores the default theme. The native SDK
  /// checks it: an invalid theme keeps the previous one and Event reports error
  /// INVALID_APPEARANCE. The server never sends a theme.</summary>
  public static void SetAppearance(Appearance appearance) {
    Check();
    // Two empty strings mean null; a built Appearance always has overrides ("{}" at least).
    string baseJson = appearance?.BaseJson ?? "";
    string overrides = appearance?.Overrides ?? "";
    if (appearance != null) {
      AppearanceValidation.EnsureJsonLength(baseJson, "The appearance JSON");
      AppearanceValidation.EnsureJsonLength(overrides,
                                            "The appearance overrides");
    }
#if UNITY_IOS && !UNITY_EDITOR
    NativeSetAppearance(baseJson, overrides);
#elif UNITY_ANDROID && !UNITY_EDITOR
    Android("appearance", baseJson, overrides);
#else
    GC.KeepAlive(baseJson);
    GC.KeepAlive(overrides);
    Unsupported(nameof(SetAppearance));
#endif
  }
  public static void SetConversationContext(Dictionary<string, object> context) {
    Check();
    if (context == null)
      throw new ArgumentNullException(nameof(context));
    var json = Json(context);
#if UNITY_IOS && !UNITY_EDITOR
    NativeContext(json);
#elif UNITY_ANDROID && !UNITY_EDITOR
    Android("context", json);
#else
    GC.KeepAlive(json);
    Unsupported(nameof(SetConversationContext));
#endif
  }
  public static void SetAttributes(Dictionary<string, object> attributes) {
    Check();
    if (attributes == null)
      throw new ArgumentNullException(nameof(attributes));
    if (attributes.Count > 64)
      throw new ArgumentException("At most 64 keys per batch.");
    var json = Json(attributes);
#if UNITY_IOS && !UNITY_EDITOR
    NativeAttributes(json);
#elif UNITY_ANDROID && !UNITY_EDITOR
    Android("attributes", json);
#else
    GC.KeepAlive(json);
    Unsupported(nameof(SetAttributes));
#endif
  }
  public static void UnsetAttributes(string[] keys) {
    Check();
    if (keys == null)
      throw new ArgumentNullException(nameof(keys));
    if (keys.Length > 64)
      throw new ArgumentException("At most 64 keys per batch.");
    if (Array.IndexOf(keys, null) >= 0)
      throw new ArgumentException("Attribute keys must be strings.", nameof(keys));
#if UNITY_IOS && !UNITY_EDITOR
    NativeUnset(Json(keys));
#elif UNITY_ANDROID && !UNITY_EDITOR
    Android("unset", (object)keys);
#else
    Unsupported(nameof(UnsetAttributes));
#endif
  }
  private const int UnreadTimeoutMilliseconds = 30_000;

  public static async Task<int> GetUnreadCountAsync() {
    Check();
#if UNITY_IOS && !UNITY_EDITOR
    return JsonUtility.FromJson<Unread>(
        await Request(NativeUnread, timeoutMilliseconds: UnreadTimeoutMilliseconds)).count;
#elif UNITY_ANDROID && !UNITY_EDITOR
    return JsonUtility.FromJson<Unread>(
        await Request(id => Android("unread", id),
                      timeoutMilliseconds: UnreadTimeoutMilliseconds)).count;
#else
    Unsupported(nameof(GetUnreadCountAsync));
    return await Task.FromResult(0);
#endif
  }
  private static async Task<string> Request(Action<string> send, int? timeoutMilliseconds = null) {
    var id = Guid.NewGuid().ToString();
    var completion = new TaskCompletionSource<string>(
        TaskCreationOptions.RunContinuationsAsynchronously);
    Pending.Add(id, completion);
    try {
      send(id);
      if (timeoutMilliseconds is int deadline) {
        using var timer = new CancellationTokenSource();
        if (await Task.WhenAny(completion.Task, Task.Delay(deadline, timer.Token)) != completion.Task)
          throw new TimeoutException("Cluefolk request timed out.");
        timer.Cancel();
      }
      return await completion.Task;
    } finally {
      Pending.Remove(id);
    }
  }
  private static void CancelPending() {
    var list = new List<TaskCompletionSource<string>>(Pending.Values);
    Pending.Clear();
    foreach (var task in list)
      task.TrySetException(
          new OperationCanceledException("The game account changed."));
  }
  internal static void Receive(string json) {
    if (initialization == Initialization.Idle)
      return;
    var message = JsonUtility.FromJson<Envelope>(json);
    if (message.type == "completion") {
      if (Pending.TryGetValue(message.requestId, out var pending)) {
        if (string.IsNullOrEmpty(message.error))
          pending.TrySetResult(message.payload);
        else
          pending.TrySetException(new CluefolkException(message.error));
      }
      return;
    }
    if (message.type == "identityTokenRequired" &&
        !string.IsNullOrEmpty(message.requestId)) {
      _ = ProvideIdentity(message.requestId);
      return;
    }
    if (message.type == "ready") {
      if (initialization != Initialization.Starting)
        return;
      initialization = Initialization.Ready;
    }
    // Plugin-side failures (invalid appearance, context...) carry the
    // code in the envelope; expose them like native SDK errors.
    if (message.type == "error" && !string.IsNullOrEmpty(message.error)) {
      if (message.error == "INITIALIZATION_FAILED" && initialization == Initialization.Starting)
        ResetInitialization();
      message.payload = Json(new Dictionary<string, string> { ["code"] = message.error });
    }
    Event(message.type, message.payload);
  }
  private static async Task ProvideIdentity(string id) {
    CancellationToken cancellation = identityCancellation.Token;
    Func<Task<string>> provider = identityProvider;
    string token = "";
    try {
      token = await IdentityProviderRunner.Run(provider, cancellation);
    } catch {
      // The native SDK can continue without an identity token.
    }
    if (cancellation.IsCancellationRequested || string.IsNullOrWhiteSpace(token)) {
      // Answer canceled requests too, so the bridge can release their callback.
      token = "";
    }
    string error = token.Length == 0 ? "IDENTITY_PROVIDER_FAILED" : "";
#if UNITY_IOS && !UNITY_EDITOR
    NativeIdentity(id, token, error);
#elif UNITY_ANDROID && !UNITY_EDITOR
    Android("completeIdentity", id, token, error);
#else
    GC.KeepAlive(token);
    GC.KeepAlive(error);
#endif
  }
  private static void CancelIdentityRequest() {
    var previous = identityCancellation;
    identityCancellation = new CancellationTokenSource();
    previous.Cancel();
    previous.Dispose();
  }
#if !(UNITY_IOS || UNITY_ANDROID) || UNITY_EDITOR
  private static readonly HashSet<string> Logged = new HashSet<string>();
  private static void Unsupported(string call) {
    if (Logged.Add(call))
      Debug.Log("Cluefolk." + call + " does nothing here; support runs in " +
                "Android and iOS players.");
  }
  // Called by the dispatcher on its first frame.
  internal static void ReportStubReady() {
    if (initialization != Initialization.Starting)
      return;
    initialization = Initialization.Ready;
    Event("ready", "{}");
  }
#endif
#if UNITY_EDITOR
  // With domain reload off (Enter Play Mode Options) static state outlives a
  // play session; each one starts uninitialized.
  [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
  private static void ResetForPlayMode() {
    Event = delegate {};
    CancelPending();
    ResetInitialization();
    Logged.Clear();
  }
#endif
  private static void Check(bool requireReady = true) {
    if (initialization == Initialization.Idle)
      throw new InvalidOperationException("Call Cluefolk.Initialize first.");
    if (System.Threading.Thread.CurrentThread.ManagedThreadId != unityThread)
      throw new InvalidOperationException(
          "Call Cluefolk on the Unity main thread.");
    if (requireReady && !IsReady)
      throw new InvalidOperationException("Wait for Cluefolk's ready event.");
  }
  private static void ValidateOrigin(string raw) {
    if (!Uri.TryCreate(raw, UriKind.Absolute, out var url) ||
        url.Scheme != "https" || !string.IsNullOrEmpty(url.UserInfo) ||
        !string.IsNullOrEmpty(url.Query) || !string.IsNullOrEmpty(url.Fragment))
      throw new ArgumentException("Cluefolk requires HTTPS URLs without " +
                                  "credentials or query parameters.");
  }
  private static string Json(object value) {
    var result = new StringBuilder();
    WriteJson(result, value, 0);
    var json = result.ToString();
    if (Encoding.UTF8.GetByteCount(json) > 15000)
      throw new ArgumentException("Cluefolk JSON exceeds its batch limit.");
    return json;
  }
  private static void WriteJson(StringBuilder output, object value, int depth) {
    if (depth > 8)
      throw new ArgumentException("JSON nesting is too deep.");
    if (value == null) {
      output.Append("null");
      return;
    }
    if (value is string text) {
      Quote(output, text);
      return;
    }
    if (value is bool boolean) {
      output.Append(boolean ? "true" : "false");
      return;
    }
    if (value is decimal exact) {
      Quote(output, exact.ToString(CultureInfo.InvariantCulture));
      return;
    }
    if (value is DateTime date) {
      Quote(output,
            date.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture));
      return;
    }
    if (value is IDictionary dictionary) {
      output.Append('{');
      bool first = true;
      foreach (DictionaryEntry pair in dictionary) {
        if (!(pair.Key is string key))
          throw new ArgumentException("JSON keys must be strings.");
        if (!first)
          output.Append(',');
        first = false;
        Quote(output, key);
        output.Append(':');
        WriteJson(output, pair.Value, depth + 1);
      }
      output.Append('}');
      return;
    }
    if (value is IEnumerable list) {
      output.Append('[');
      bool first = true;
      foreach (var item in list) {
        if (!first)
          output.Append(',');
        first = false;
        WriteJson(output, item, depth + 1);
      }
      output.Append(']');
      return;
    }
    if (value is byte || value is sbyte || value is short || value is ushort ||
        value is int || value is uint || value is long || value is ulong ||
        value is float || value is double) {
      var raw = Convert.ToString(value, CultureInfo.InvariantCulture);
      if (raw == "NaN" || raw == "Infinity" || raw == "-Infinity")
        throw new ArgumentException("JSON numbers must be finite.");
      output.Append(raw);
      return;
    }
    throw new ArgumentException("Unsupported JSON value.");
  }
  internal static void Quote(StringBuilder output, string value) {
    output.Append('"');
    for (int index = 0; index < value.Length; index++) {
      char c = value[index];
      switch (c) {
      case '"':
        output.Append("\\\"");
        break;
      case '\\':
        output.Append("\\\\");
        break;
      case '\b':
        output.Append("\\b");
        break;
      case '\f':
        output.Append("\\f");
        break;
      case '\n':
        output.Append("\\n");
        break;
      case '\r':
        output.Append("\\r");
        break;
      case '\t':
        output.Append("\\t");
        break;
      default:
        if (c < 32 ||
            char.IsHighSurrogate(c) &&
                (index + 1 >= value.Length ||
                 !char.IsLowSurrogate(value[index + 1])) ||
            char.IsLowSurrogate(c) &&
                (index == 0 || !char.IsHighSurrogate(value[index - 1])))
          output.Append("\\u" + ((int)c).ToString("x4"));
        else
          output.Append(c);
        break;
      }
    }
    output.Append('"');
  }
  [Serializable]
  private sealed class Envelope {
    public string type = "";
    public string requestId = "";
    public string error = "";
    public string payload = "";
  }
  [Serializable]
  private sealed class Unread {
    public int count = 0;
  }
#if UNITY_ANDROID && !UNITY_EDITOR
  private static void Android(string method, params object[] args) {
    using (var bridge = new AndroidJavaClass("com.cluefolk.sdk.UnityBridge"))
        bridge.CallStatic(method, args);
  }
#endif
#if UNITY_IOS && !UNITY_EDITOR
  [DllImport("__Internal", EntryPoint = "CLF_Initialize")]
  private static extern void NativeInitialize(string project, string api,
                                              string logo, string receiver);
  [DllImport("__Internal", EntryPoint = "CLF_Login")]
  private static extern void NativeLogin(string token, string requestId);
  [DllImport("__Internal", EntryPoint = "CLF_SetIdentityProvider")]
  private static extern void NativeSetIdentityProvider(int enabled);
  [DllImport("__Internal", EntryPoint = "CLF_Identity")]
  private static extern void NativeIdentity(string requestId, string token,
                                            string error);
  [DllImport("__Internal", EntryPoint = "CLF_Open")]
  private static extern void NativeOpen();
  [DllImport("__Internal", EntryPoint = "CLF_Language")]
  private static extern void NativeLanguage(string language);
  [DllImport("__Internal", EntryPoint = "CLF_SetPlayerId")]
  private static extern void NativeSetPlayerId(string playerId);
  [DllImport("__Internal", EntryPoint = "CLF_Push")]
  private static extern int NativePush(string json, int opened);
  [DllImport("__Internal", EntryPoint = "CLF_OpenChat")]
  private static extern void NativeOpenChat(string category, string message);
  [DllImport("__Internal", EntryPoint = "CLF_Close")]
  private static extern void NativeClose();
  [DllImport("__Internal", EntryPoint = "CLF_Logout")]
  private static extern void NativeLogout();
  [DllImport("__Internal", EntryPoint = "CLF_SetAppearance")]
  private static extern void NativeSetAppearance(string baseJson, string overrides);
  [DllImport("__Internal", EntryPoint = "CLF_Context")]
  private static extern void NativeContext(string json);
  [DllImport("__Internal", EntryPoint = "CLF_Attributes")]
  private static extern void NativeAttributes(string json);
  [DllImport("__Internal", EntryPoint = "CLF_Unset")]
  private static extern void NativeUnset(string json);
  [DllImport("__Internal", EntryPoint = "CLF_Unread")]
  private static extern void NativeUnread(string requestId);
#endif
}
/// <summary>Color mode of the support widget: follow the device, or always
/// light or dark.</summary>
public enum AppearanceMode { System, Light, Dark }

/// <summary>How the support screen turns. Game: like the game (landscape,
/// portrait or both). Free: upright or sideways regardless of the game; on iOS
/// within the orientations the app allows.</summary>
public enum AppearanceRotation { Game, Free }

/// <summary>A shortcut of the topics block. Category is a conversation
/// category key of the project; Icon is up to 32 characters (for example an
/// emoji) or a PNG or JPEG data URL.</summary>
public sealed class AppearanceTopic {
  public string Label { get; }
  public string Category { get; }
  public string Icon { get; }
  public AppearanceTopic(string label, string category, string icon) {
    Label = label ?? throw new ArgumentNullException(nameof(label));
    Category = category ?? throw new ArgumentNullException(nameof(category));
    Icon = icon ?? throw new ArgumentNullException(nameof(icon));
    AppearanceValidation.Topic(Label, Category, Icon);
  }
}

/// <summary>The support widget's theme for Cluefolk.SetAppearance: title,
/// color mode, light and dark colors, home screen blocks and how the support
/// screen turns. Build it from the file downloaded in Settings → Widget →
/// Download for build (for example a TextAsset), from the default theme, or
/// either with changes in code. The native SDK checks the result when it is
/// set, the way the widget does.</summary>
public sealed class Appearance {
  // The theme file ("" for the default theme) and the changes made in code as
  // JSON, which the native SDK applies with its own Appearance.Builder.
  internal readonly string BaseJson;
  internal readonly string Overrides;

  private Appearance(string baseJson, string overrides) {
    BaseJson = baseJson;
    Overrides = overrides;
  }

  /// <summary>Setters replace the block of their type or add it, keeping the
  /// order welcome, topics, contact.</summary>
  public sealed class Builder {
    private readonly string baseJson;
    private string title;
    private string mode;
    private string rotation;
    private string[] lightColors;
    private string[] darkColors;
    private string[] welcome;
    private string topicsTitle;
    private AppearanceTopic[] topics;
    private string[] contact;

    /// <summary>json is the text of the file from Settings → Widget →
    /// Download for build; null starts from the default theme.</summary>
    public Builder(string json = null) {
      baseJson = AppearanceValidation.BaseJson(json);
    }

    public Builder Title(string title) {
      if (title == null)
        throw new ArgumentNullException(nameof(title));
      AppearanceValidation.Title(title);
      this.title = title;
      return this;
    }

    public Builder Mode(AppearanceMode mode) {
      this.mode = mode switch {
        AppearanceMode.System => "system",
        AppearanceMode.Light => "light",
        AppearanceMode.Dark => "dark",
        _ => throw new ArgumentOutOfRangeException(nameof(mode)),
      };
      return this;
    }

    public Builder Rotation(AppearanceRotation rotation) {
      this.rotation = rotation switch {
        AppearanceRotation.Game => "game",
        AppearanceRotation.Free => "free",
        _ => throw new ArgumentOutOfRangeException(nameof(rotation)),
      };
      return this;
    }

    /// <summary>Five #RRGGBB colors of the light theme; the widget derives the rest.</summary>
    public Builder LightColors(string accent, string action, string background, string surface, string text) {
      lightColors = Colors(accent, action, background, surface, text);
      return this;
    }

    /// <summary>Five #RRGGBB colors of the dark theme; the widget derives the rest.</summary>
    public Builder DarkColors(string accent, string action, string background, string surface, string text) {
      darkColors = Colors(accent, action, background, surface, text);
      return this;
    }

    public Builder Welcome(string title, string text) {
      if (title == null)
        throw new ArgumentNullException(nameof(title));
      if (text == null)
        throw new ArgumentNullException(nameof(text));
      AppearanceValidation.BlockTitle(title, "welcome");
      AppearanceValidation.BlockText(text, "welcome");
      welcome = new[] { title, text };
      return this;
    }

    /// <summary>Up to 12 topics; each opens a new conversation in its category.</summary>
    public Builder Topics(string title, params AppearanceTopic[] items) {
      AppearanceValidation.Topics(title, items);
      topicsTitle = title;
      topics = (AppearanceTopic[])items.Clone();
      return this;
    }

    public Builder Contact(string title, string text) {
      if (title == null)
        throw new ArgumentNullException(nameof(title));
      if (text == null)
        throw new ArgumentNullException(nameof(text));
      AppearanceValidation.BlockTitle(title, "contact");
      AppearanceValidation.BlockText(text, "contact");
      contact = new[] { title, text };
      return this;
    }

    /// <summary>Records the theme for SetAppearance. The native SDK checks it
    /// there; a failure is reported as error INVALID_APPEARANCE.</summary>
    public Appearance Build() {
      AppearanceValidation.EnsureSerializedLength(
          OverridesLength(AppearanceValidation.JsonStringLength));
      AppearanceValidation.EnsureSerializedLength(
          OverridesLength(AppearanceValidation.JsonStringUtf8Length));
      var fields = new List<string>();
      if (title != null)
        fields.Add(Field("title", JsonString(title)));
      if (mode != null)
        fields.Add(Field("mode", JsonString(mode)));
      if (rotation != null)
        fields.Add(Field("rotation", JsonString(rotation)));
      var colors = new List<string>();
      if (lightColors != null)
        colors.Add(Field("light", Palette(lightColors)));
      if (darkColors != null)
        colors.Add(Field("dark", Palette(darkColors)));
      if (colors.Count > 0)
        fields.Add(Field("colors", JsonObject(colors.ToArray())));
      if (welcome != null)
        fields.Add(Field("welcome", JsonObject(Field("title", JsonString(welcome[0])), Field("text", JsonString(welcome[1])))));
      if (topics != null) {
        var items = new string[topics.Length];
        for (int i = 0; i < topics.Length; i++)
          items[i] = JsonObject(Field("label", JsonString(topics[i].Label)), Field("category", JsonString(topics[i].Category)),
                            Field("icon", JsonString(topics[i].Icon)));
        fields.Add(Field("topics", JsonObject(Field("title", JsonString(topicsTitle)), Field("items", "[" + string.Join(",", items) + "]"))));
      }
      if (contact != null)
        fields.Add(Field("contact", JsonObject(Field("title", JsonString(contact[0])), Field("text", JsonString(contact[1])))));
      string overrides = JsonObject(fields.ToArray());
      AppearanceValidation.EnsureJsonLength(overrides,
                                            "The appearance overrides");
      return new Appearance(baseJson, overrides);
    }

    private static string JsonString(string value) {
      var output = new StringBuilder(value.Length + 2);
      Cluefolk.Quote(output, value);
      return output.ToString();
    }

    private static string Field(string key, string json) { return JsonString(key) + ":" + json; }

    private static string JsonObject(params string[] fields) { return "{" + string.Join(",", fields) + "}"; }

    private static string Palette(string[] colors) {
      var fields = new string[ColorKeys.Length];
      for (int i = 0; i < ColorKeys.Length; i++)
        fields[i] = Field(ColorKeys[i], JsonString(colors[i]));
      return JsonObject(fields);
    }

    private static readonly string[] ColorKeys = { "accent", "action", "background", "surface", "text" };

    private static string[] Colors(string accent, string action, string background, string surface, string text) {
      var colors = new[] { accent, action, background, surface, text };
      for (int i = 0; i < colors.Length; i++)
        AppearanceValidation.Color(colors[i], ColorKeys[i]);
      return colors;
    }

    // Exact size of the overrides JSON generated below, calculated before any
    // large intermediate strings are allocated.
    private long OverridesLength(Func<string, int> stringLength) {
      long length = 2;
      int count = 0;
      void Add(long fieldLength) {
        if (count++ > 0)
          length++;
        length += fieldLength;
      }
      if (title != null)
        Add(FieldLength("title", StringLength(title, stringLength), stringLength));
      if (mode != null)
        Add(FieldLength("mode", StringLength(mode, stringLength), stringLength));
      if (rotation != null)
        Add(FieldLength("rotation", StringLength(rotation, stringLength), stringLength));
      int colorCount = (lightColors != null ? 1 : 0) +
                       (darkColors != null ? 1 : 0);
      if (colorCount > 0) {
        long colorsLength = 2;
        int palettes = 0;
        if (lightColors != null) {
          colorsLength += FieldLength("light", PaletteLength(lightColors, stringLength), stringLength);
          palettes++;
        }
        if (darkColors != null) {
          if (palettes > 0)
            colorsLength++;
          colorsLength += FieldLength("dark", PaletteLength(darkColors, stringLength), stringLength);
        }
        Add(FieldLength("colors", colorsLength, stringLength));
      }
      if (welcome != null)
        Add(FieldLength("welcome", TextBlockLength(welcome, stringLength), stringLength));
      if (topics != null) {
        long arrayLength = 2;
        for (int index = 0; index < topics.Length; index++) {
          if (index > 0)
            arrayLength++;
          long itemLength = 2 + FieldLength("label", StringLength(topics[index].Label, stringLength), stringLength) +
                            1 + FieldLength("category", StringLength(topics[index].Category, stringLength), stringLength) +
                            1 + FieldLength("icon", StringLength(topics[index].Icon, stringLength), stringLength);
          arrayLength += itemLength;
        }
        long topicsLength = 2 + FieldLength("title", StringLength(topicsTitle, stringLength), stringLength) +
                            1 + FieldLength("items", arrayLength, stringLength);
        Add(FieldLength("topics", topicsLength, stringLength));
      }
      if (contact != null)
        Add(FieldLength("contact", TextBlockLength(contact, stringLength), stringLength));
      return length;
    }

    private static long TextBlockLength(string[] block,
                                        Func<string, int> stringLength) {
      return 2 + FieldLength("title", StringLength(block[0], stringLength), stringLength) + 1 +
             FieldLength("text", StringLength(block[1], stringLength), stringLength);
    }

    private static long PaletteLength(string[] colors,
                                      Func<string, int> stringLength) {
      long length = 2;
      for (int index = 0; index < ColorKeys.Length; index++) {
        if (index > 0)
          length++;
        length += FieldLength(ColorKeys[index],
                              StringLength(colors[index], stringLength),
                              stringLength);
      }
      return length;
    }

    private static long FieldLength(string key, long jsonLength,
                                    Func<string, int> stringLength) {
      return StringLength(key, stringLength) + 1 + jsonLength;
    }

    private static int StringLength(string value,
                                    Func<string, int> stringLength) {
      return stringLength(value);
    }
  }
}

[UnityEngine.Scripting.Preserve]
internal sealed class CluefolkDispatcher : MonoBehaviour {
  [UnityEngine.Scripting.Preserve]
  public void OnNativeMessage(string json) {
    if (Cluefolk.IsCurrentDispatcher(gameObject))
      Cluefolk.Receive(json);
  }
#if !(UNITY_IOS || UNITY_ANDROID) || UNITY_EDITOR
  // No native SDK reports ready here.
  private void Start() {
    if (Cluefolk.IsCurrentDispatcher(gameObject))
      Cluefolk.ReportStubReady();
  }
#endif
}
}
