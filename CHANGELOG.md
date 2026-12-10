# Changelog

## 0.4.1 — 2026-12-10

- Wait for the native account switch to complete before resolving identity login.
- Allow SDK initialization to retry after a native startup failure and expose native error codes through CluefolkException.
- Use Android SDK 0.4.1 and the iOS SDK 0.4.1 framework with the updated support widget.

## 0.4.0 — 2026-12-09

- `OpenChat(category, message)` replaces `OpenConversation`: it opens the player's chat, optionally preselecting a category for a new conversation and prefilling an empty message field. `Open()` still opens the home screen.
- A tapped push notification (`HandlePush(data, opened: true)`) opens the chat.
- In the Editor and on desktop players the API no longer throws: `Initialize` logs once and reports `ready`, other calls log once and do nothing, and `GetUnreadCountAsync` returns 0. The runtime assembly is now included on every platform.
- The identity provider is asked for a token once when support opens while the player is anonymous; without a provider nothing waits for a token.
- `conversationStatusChanged` reports `new`, `active`, `awaiting_confirmation` or `resolved`.
- Uses Android SDK 0.4.0 and the iOS SDK 0.4.0 framework (bridge protocol 3).

## 0.3.2 — 2026-11-03

- Use Android SDK 0.3.2 and the iOS SDK 0.3.2 framework, including bounded image handling, strict bridge validation and the iOS privacy manifest.
- Reject oversized or unsafe appearance values and embedded PNG/JPEG icons in C# before JSON serialization or native interop.
- Fail Android builds when an existing Cluefolk dependency is stale, dynamic or ambiguous instead of accepting a substring match.
- Verify clean, version-matched iOS SDK sources, the expected widget digest and a checked-in XCFramework content checksum during release/build workflows.
- Bound identity provider requests to the native 15-second timeout and cancel stale requests when the provider or game account changes.
- Compile Editor, Android-player and iOS-player sources separately in hosted CI and run security and artifact integrity checks.

## 0.3.1 — 2026-11-02

- Uses Android SDK 0.3.1 from Maven Central and the iOS SDK 0.3.1 framework, with the updated support screen: replies signed with the operator's first name, compact delivery ticks, no player ID inside a conversation, and the "Talk to the team" button at the bottom of the home screen.

## 0.3.0 — 2026-11-02

First public release.

- Install from `https://github.com/cluefolk/unity-sdk.git#0.3.0`; no native files to copy by hand.
- Android builds add `com.cluefolk:android-sdk` 0.3.0 from Maven Central and switch AndroidX on.
- iOS builds link and embed the bundled `Cluefolk.xcframework`.
- Builds stop with a clear message below Android API 24 or iOS 15.
