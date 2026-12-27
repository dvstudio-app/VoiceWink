# Changelog

The user-visible changes in each VoiceWink release, newest first, in plain language. A release
starts with its highlights, if it has any; smaller improvements and bug fixes follow.

For the complete release history and earlier versions, see
https://github.com/dvstudio-app/VoiceWink/releases.

<!-- Format note (maintainers): keep the version headings in exactly their current shape, and
     keep the Unreleased heading at the top - scripts/bump-version.ps1 rolls that section on every
     bump, and the in-app What's-new dialog parses these headings. The script decides the section
     has content by looking for bullet lines, not for sub-headings.
     Under Unreleased, a change adds one short line under "New", "Improved" or "Fixed" (level-3
     headings; add the one you need). A change users won't notice gets no line. A released version
     has "Highlights" (at most 5, each "**Title**: one sentence"), "Improved" and "Fixed".
     Two hidden comments can end a line: "page: Dictionary" gives a highlight a "Show me" button that
     opens that sidebar page; "new in: X.Y.Z" leaves the line out of a list that also covers that
     version, for a fix or change to something that version brought.
     ChangelogFormatTests checks all of this.
     Do not repeat a literal version heading anywhere in this
     preamble (this comment included): the roll finds the Unreleased section with a plain substring
     search, so an earlier copy of that heading text silently captures it and the release ships
     without a changelog entry. -->

## [Unreleased]

## [1.142.446] - 2026-12-27

### Improved

- What's new starts with the main changes; smaller improvements and bug fixes open with a click.

## [1.141.445] - 2026-12-27

### Highlights

- **Snippets**: Say a short phrase, such as "my address", to paste a saved text. <!-- page: Dictionary -->
- **Set a hotkey by pressing it**: Click the hotkey and press the new one. A mouse's Back or Forward button works too. <!-- page: Settings -->
- **Search in Settings**: Type what you are looking for and go straight to it, on any page. <!-- page: Settings -->
- **See what AI changed**: Home says which steps changed your last dictation and can show the original. <!-- page: Home -->
- **Switch language with a hotkey**: Move between your languages without opening VoiceWink. The pill shows which one is on. <!-- page: Settings -->

### Improved

- "Paste without AI": skip a slow AI rewrite with the button on the recorder pill.
- App Mode: a rule can switch enhancement off for one app, and deleting a rule asks first.
- Transcribe File: files too large for your cloud provider can use a local model, and missing parts are reported.
- Image generation has its own switch. It starts off unless you have used it.
- History: preview beside the list, how long it is kept, and which dictations stayed on this PC.
- A reminder to check the numbers when AI may have changed one.
- Built-in AI models accept text about twice as long.
- Import your word list from Handy.
- Install a model from a file you downloaded. A stopped download usually continues where it was.
- For company networks: a connection check, a page for IT teams, and errors that name a blocked address.
- AI Enhancement is tidier: settings fold away once a model works, with fewer buttons on each card.
- API key boxes have an X to empty them and say why a key can't be checked.
- A sound when something fails, and a message when the last dictation is still processing.
- VoiceWink says when settings can't be saved, or when a speech model can't run on this PC.
- Settings: rarely changed options are under Advanced, and you can clear the logs.
- Home shows the language it heard, how to cancel with Esc, and time saved as an estimate.
- Models and AI Enhancement say when an Ollama model sends text to Ollama's cloud.
- Long text scrolls with the keyboard, and more messages link to the page they mention.
- Retry shows the progress when a speech model has to download first.

### Fixed

- Text and buttons are no longer cut off in narrow windows or at larger text sizes.
- A good API key is no longer called invalid behind a VPN.
- No more false device warning when activating a license behind a web filter.
- The window no longer freezes on a slow disk while a built-in model starts.
- You can dictate again right after cancelling a Whisper transcription with My languages on. <!-- new in: 1.140.444 -->
- Pressing Enter in setup no longer cancels a model download.
- A dictation keeps the Whisper model it started with.
- Home keeps your last transcription after a restart, an update or making an image.
- Plain messages instead of technical errors when an update or an AI provider fails.
- Report a problem keeps your line breaks and no longer opens the email by surprise.
- Correct a word opens with the cursor in the box, and results scroll into view.
- The New image form also works after a dictation made while it was open.
- The tray icon names a new hotkey right away.
- The Log Viewer keeps showing new lines after midnight.

## [1.140.444] - 2026-12-23

### Highlights

- **Local only**: One switch that blocks cloud speech, cloud AI and image generation. <!-- page: Settings -->
- **Say what to change**: From the tray menu, tell VoiceWink how to change your last dictation, then copy the new version.
- **My languages**: Choose up to three languages for auto-detect with Whisper or Deepgram. <!-- page: Models -->
- **"Format as an email"**: Say it at the start or end of a dictation. Chat messages and coding prompts work too.

### Improved

- App Mode: ready-made rules, pick a running app, and see which rule wins.
- Transcribe File: run an enhancement and save the result.
- Connects on company networks where the proxy asks for your Windows login.
- Home shows the speech model, language, microphone and prompt in use, and whether your last dictation was heard, rewritten and pasted.
- Try an enhancement on a sample, choose one when you run AI again, and translate into any language.
- Longer dictations fit the cloud providers' size limit, and one that is too long is kept for Retry.
- A failed recording is kept until a later one succeeds, and Retry shows where the text will go.
- The recorder pill says when a recording is too short, and its messages open the right page.
- Setup checks your hotkey, starts the model download sooner and accepts a license key.
- Screen readers announce each step and reach more buttons; grey text is easier to read.
- Help in the tray menu, a link to the API key guide, and problem reports without an email app.
- "Best for this PC" marks the recommended model, and AI Enhancement is clearer about when AI runs.

### Fixed

- Whisper no longer loses speech after a long silence.
- Settings are saved even when another program briefly locks the file.
- Detailed 8K images from Gemini no longer fail.
- The crash notice appears only when VoiceWink itself crashed or froze.

## [1.139.443] - 2026-12-22

### Improved

- Correct a misheard word from Home or History, and add a word with its replacement in one step.
- Say "new line" or "new paragraph" without AI enhancement.
- "Keep the plain text" when an AI rewrite is slow, and the time so far on the pill.
- Whisper is faster on the processor, and VoiceWink uses less power while it waits.
- Undo a deleted History entry, word or replacement for five seconds.
- Your own changes to a built-in enhancement survive updates, and can be reset.
- Your clipboard comes back once your text has arrived.
- Quit from the sidebar or with Ctrl+Q.
- The free trial shows the time left, and the License page is clearer.

### Fixed

- Running AI again no longer adds to your time saved.
- If VoiceWink closes unexpectedly while it has your sound muted, it offers to unmute at the next start.

## [1.139.442] - 2026-12-19

### Highlights

- **See what dictation still needs**: Home and the tray icon say when a speech model, an API key or a microphone is missing, with a link to fix it.
- **Know where your data goes**: The Models page and setup say whether audio stays on this PC or goes to a provider. The active model card also says where AI text goes.

### Improved

- When the hotkey stops working, Home and the tray icon say so, and Home offers to restart VoiceWink.
- A notification says when VoiceWink is ready after the first speech model downloads.
- After VoiceWink closes unexpectedly, Home says so at the next start, with a link to report it.
- Setup now asks whether holding the hotkey also presses Enter after pasting. On a new install it is off unless you pick it.
- Setup preselects your Windows display language and shows which languages Auto-detect covers.
- Turning on AI Enhancement with no model ready offers the built-in model for this PC, or a cloud API key.
- Clicking a recorder pill message that names the Models or AI Enhancement page now opens that page.
- The first time you close the window or minimize it to the tray, a notification says VoiceWink is still running and which key starts dictation. The tray icon's tooltip shows that key too.
- Settings and setup now say the recording mute silences PC sound, calls included. Setup has a switch to turn it off.
- Automatic updates now wait for 10 minutes without keyboard or mouse input, restart in the tray, and show What's new when you next open the window.

### Fixed

- Push-to-talk no longer presses Enter after a failed or skipped AI rewrite, lost speech or a Retry: the text is pasted but not sent.
- A failed translation is no longer pasted in the original language; the transcript stays in History.
- An App Mode rule that picks a local model no longer falls back to a cloud model when that model fails to load or the app can't be identified.
- When Windows blocks microphone access, the recorder now says so instead of "Recording failed", and clicking it opens the Windows privacy setting.
- If part of a dictation isn't transcribed and the paste fails, the recorder now says so, keeps the recording and offers Retry.
- An empty reply from the AI model now counts as a failed rewrite, with a warning, and Enter is not pressed.
- Quitting VoiceWink while it measures a speech model's speed no longer crashes it.

## [1.138.441] - 2026-12-12

### Improved

- Tell a friend shows each way to share with its own icon.

### Fixed

- Clicking "Leave a review" or "Rate VoiceWink in the Microsoft Store" no longer closes VoiceWink.
- Pasting an image into Edge now preserves its transparent background.

## [1.137.440] - 2026-12-10

### Improved

- Image generation now has its own API key, separate from AI enhancement. Keys you already saved carry over.

### Fixed

- Setup no longer shows a false install warning when VoiceWink is slow to start after installing.

## [1.136.439] - 2026-12-09

### Highlights

- **Gemini image options**: Choose sizes up to 8K and PNG, JPEG or a transparent background. Nano Banana 3 is the new default.

### Improved

- Images over 50 MB, such as 8K images, can now be used as reference images.
- More Gemini image models offer the Format and Thinking options.
- Gemini's newer image models take up to 14 reference images.
- History shows every image option, the image's pixel size, and what you asked for when the model needed a different setting.
- History's CSV export includes the image options.
- The License page now explains when its automatic check blocks an activation or deactivation.

### Fixed

- History's "Load more" no longer skips rows after a failed load.
- A Retry or "Run again" dialog left open while a recording failed to start no longer runs against the wrong window.

## [1.135.438] - 2026-12-05

### Improved

- Transcribing an audio file now needs a license or an active free trial, like dictation.
- An activated license keeps working on this PC after Lemon Squeezy closes on 31 March 2027.
- Redo and Retry now need an active license or free trial, like dictation.

### Fixed

- Dictating with a speech model whose download you cancelled now says so, instead of "Transcription failed".
- Stopping the microphone test right away now says it heard too little speech, not that no sound reached VoiceWink.
- A recording that fails to start no longer discards the previous recording you could Retry.

## [1.134.437] - 2026-12-01

### Improved

- The microphone test's settings link now opens your microphone's own settings page.
- The microphone test has a cleaner layout: results in a coloured box, numbered steps, and its buttons in the dialog's button row.
- Messages and confirmations share one look; delete and reset buttons are red, and Enter no longer confirms them.
- The App Mode, AI enhancement and retry forms share one layout, and screen readers name every field.
- The image options and backup import dialogs use the same layout, and screen readers name every field.
- What's new, Tell a friend, Restart and the other small dialogs share the same look.
- The terms and Report a problem dialogs share the same look, and screen readers name the report's fields.

### Fixed

- Image generation shows the provider's error when it gives up on a slow image, instead of retrying until a 5-minute timeout.
- "Delete all my data" and both "Add from template" lists now work with the keyboard and Narrator.

## [1.133.436] - 2026-11-30

### Improved

- The microphone test listens longer, so it misses cut-outs less often.
- After a passing microphone test, Home warns again if your dictations still lose speech.
- When the microphone test finds cut-outs, its first step is now turning off Windows Audio enhancements.

## [1.132.435] - 2026-11-29

### Highlights

- **Microphone test**: Finds noise cancellation that cuts out your speech, in setup and in Settings → Audio.

### Improved

- Home now tells you when your microphone keeps cutting out speech, with a link to the test.
- Windows now shows DV Studio as VoiceWink's publisher in Installed apps.
- Importing a file with no Dictionary on the Dictionary page now says there is nothing to import.

## [1.131.434] - 2026-11-23

### Improved

- The pill now shows "Waiting for image options..." while an image prompt waits for its options.

### Fixed

- Run again no longer opens for a dictation you closed with the pill's ×.

## [1.130.433] - 2026-11-22

### Highlights

- **Coding agent enhancement**: Rewrites dictation as an instruction for a coding agent.

### Fixed

- AI enhancement with Gemini 2.5 Flash keeps working after Google's model change on 1 December.
- The Gemini model list for AI enhancement hides Genie 4, which cannot write text.

## [1.129.432] - 2026-11-16

### Improved

- Built-in AI: a model file the VoiceWink server cannot deliver now downloads from Hugging Face, if it is published there.
- Built-in AI: after an update, VoiceWink offers to replace a retired model with the one recommended for this PC.
- Built-in AI: a dictation made while a model is still being checked now pastes the transcript and offers the AI version to copy when it is ready.

## [1.128.431] - 2026-11-15

### Highlights

- **New built-in AI models**: Nemotron 3.5 Bolt and Gemma 4 E4B are the new recommended models.

### Improved

- Built-in AI: Qwen3.5 2B, 4B and 9B are no longer offered for download; a downloaded one keeps working.
- Built-in AI: a Qwen3.5 model in use now offers a switch to the model recommended for your PC.
- Built-in AI: the models can think before they reply (off by default; replies take much longer).
- Transcribe Audio File now shows the language beside the model.
- Transcribe Audio File now uses the speech recognition language set on the enhancement in use.
- Deleting a History item now selects the one below it, or the one above if it was last.
- Importing a settings backup applies it at once and says how many settings were refused.

### Fixed

- Redo and Retry no longer open an out-of-date picker after a new dictation or a History delete.
- Editing or deleting an App Mode or enhancement from a damaged settings backup now changes only the one you picked.
- Dictating into a VoiceWink dialog now pastes, even if you pressed redo or Retry while it was open.

## [1.127.430] - 2026-11-14

### Improved

- If Parakeet misses part of a long dictation, the pill now says so and offers Retry.
- With GPU acceleration off, VoiceWink no longer recommends a built-in AI model too slow for your PC.
- History and the exports show the microphone a dictation was recorded with.
- OpenAI is retiring GPT-4o Transcribe and GPT-4o Mini Transcribe; if you use either, VoiceWink now uses GPT Transcribe instead.
- The Dictionary now tells you when a word you add is already in the list.
- Audio Transcribe shows how long a file has been transcribing, and how much a local model has done.
- A model download that loses the network for up to a minute now carries on where it stopped.

### Fixed

- The Gemini model list on the AI Enhancement page no longer shows gemini-decision-1, which can't generate text.
- Times in the data export's JSON files are now marked as UTC.
- Hotkeys work again while VoiceWink's own window is in front.
- "Reset all settings" now clears an enhancement hotkey that conflicts with the default recording hotkey.
- A damaged App Mode list, such as one from a settings backup, is now kept in your settings file instead of being overwritten.
- A Dictionary warning now clears as soon as your next change is saved.
- Enhancements and App Modes imported from a settings backup no longer revert before you restart.
- A damaged App Mode entry, such as one from a settings backup, no longer breaks your other App Modes.
- An enhancement's hotkey, removed to settle a hotkey conflict, no longer comes back.

## [1.126.429] - 2026-11-14

### Improved

- If your local AI server stops before it replies, the pill says "Local AI connection lost" within seconds, instead of "Enhancement timed out".
- Leftover generated images with no History entry now go to the Recycle Bin, even with Auto-delete old transcriptions off.
- Qwen3.5 2B is no longer recommended as a built-in AI model; where no other model suits the PC, a cloud provider is recommended.
- AI Enhancement now says what each built-in AI model is recommended for.
- The built-in AI models' Accuracy stars are re-measured.
- The app now says "enhancement" instead of "prompt", except where you edit the prompt text.
- The Trigger Words dialog of an image generation enhancement now says the trigger word goes at the start.

### Fixed

- A paste now tries once more when Windows briefly refuses the clipboard, instead of failing.
- In setup, double-clicking Continue without an API key no longer skips the missing-key warning.
- Exporting your data no longer freezes the window.
- History search now finds words with accented capitals, like "Über".
- A "Translate to…" enhancement whose reply comes back untranslated now shows as failed, and your own text is pasted.
- The Dictionary no longer adds a word twice when it differs only in capital letters.
- Exported history now labels its timestamps as UTC.
- A damaged list of enhancements, such as one from a settings backup, is now kept in your settings file instead of being overwritten by the defaults.

## [1.125.428] - 2026-11-11

### Improved

- The Dictionary refuses a word replacement that undoes another and lists any that already do.

### Fixed

- Setup no longer finishes with AI enhancement on and no usable AI model.
- Removed filler words such as "um" no longer leave a stray comma behind.
- Filler word removal no longer capitalises words elsewhere in the text, such as "iPhone" becoming "IPhone".
- With Restore clipboard on, two pastes close together now restore what you had copied, not the first transcript.

## [1.125.427] - 2026-11-10

### Highlights

- **Redo with another model**: Transcribe your last recording again with another model, from ↻ or the Redo last hotkey.

### Fixed

- Fewer missed hotkey presses when you use touch or a pen.
- Dictating with the taskbar, tray or desktop in front no longer shows Done when nothing was pasted.

## [1.124.426] - 2026-11-09

### Improved

- The recording pill now warns you when the microphone stops sending audio.
- OpenAI's gpt-image-2.6 Flare and Sunburst now offer XHigh and Max quality, the 1K/2K/4K sizes and the 2:1, 1:2 and 9:21 ratios.

### Fixed

- Fixed a crash when the microphone in use was unplugged or turned off.

## [1.123.425] - 2026-11-04

### Improved

- Built-in AI models reply sooner and finish faster when they run on the processor.
- A model download stopped by a full disk now picks up where it stopped.

### Fixed

- Fixed a rare crash when quitting VoiceWink.
- The main window now stops at a minimum size, so dialogs no longer cut off their buttons.
- Double-clicking Continue or Back in setup now moves one step, not two.

## [1.122.423] - 2026-11-01

### Improved

- Report a problem now says what raw prompt logs contain.

### Fixed

- On a PC with no microphone, recording now says "No microphone found" instead of "Recording failed".
- The Microphone list in Settings now updates as soon as you plug in or unplug a microphone.
- Activating on a network that silently blocks the license server now asks you to check your connection instead of warning that a device may still count against your license.
- Starting a new image right after cancelling one now shows "Generating image…" and its Stop button at once.
- If Windows doesn't show the tray icon at first, VoiceWink now tries again instead of running without it.
- The GPU line on the Models page no longer says your graphics card will be checked when VoiceWink restarts.
- Turning off GPU acceleration no longer asks you to restart when every local model already runs on the processor.
- After a failed GPU check, "Restart now" no longer brings the same dialog back.
- Uninstalling VoiceWink no longer leaves a VoiceWinkApp folder behind.
- Redo and Retry pressed while a VoiceWink dialog is open now go ahead once you close that dialog.

## [1.122.422] - 2026-10-30

### Improved

- Exported history now shows how long each new recording was.
- Warnings that a device may still count against your license now stay on the License page until you dismiss them.

### Fixed

- Fixed AVIF images sometimes being unavailable as references until VoiceWink restarted.
- Changing network adapters is less likely to make your license invalid.
- If the free trial can't be saved, VoiceWink now says so instead of appearing to start it.
- Activating from an out-of-date License page no longer uses up a second device.

## [1.121.420] - 2026-10-27

### Highlights

- **Cancel a recording**: Press Escape while holding the hotkey, press Escape twice quickly, or click × on the recorder. Nothing is transcribed or pasted.

### Fixed

- Automatic update checks and the daily license check now run about once a day, even on a PC that sleeps instead of restarting.

## [1.120.419] - 2026-10-26

### Highlights

- **Move your Dictionary to another PC**: Export and import it on the Dictionary page, or together with your settings in Settings → Settings backup.

### Improved

- The time saved on Home now shows workdays, hours and minutes; a workday is 8 hours.
- License page: answer "How did you find VoiceWink?" and share VoiceWink by email, WhatsApp, LinkedIn or X.
- The privacy policy now covers your answer to "How did you find VoiceWink?"; you will be asked to accept it once.

### Fixed

- Dictionary replacements containing $ are now pasted exactly as typed.
- Dictionary replacements now match words that start or end with a symbol, such as C++ or .NET.

## [1.119.418] - 2026-10-24

### Improved

- The privacy policy now covers counting model downloads and clicks on the website's Microsoft Store and GitHub links; DV Studio cannot tell which are yours. You will be asked to accept it once.

### Fixed

- Fixed a freeze that could happen while a 4K generated image arrived.
- A chat or e-mail you dictate in another language is no longer pasted in English.
- When Parakeet's engine file is blocked from opening, the message no longer calls it damaged.

## [1.118.417] - 2026-10-19

### Improved

- Switching between All, Text and Images in History is faster.

## [1.118.416] - 2026-10-19

### Highlights

- **Your text stays out of clipboard history**: Text VoiceWink pastes is no longer kept in Windows clipboard history or synced to your other devices.

### Improved

- The privacy policy is rewritten to be shorter and clearer; you will be asked to accept it, and the updated license agreement, once.
- Express setup now asks whether to check for updates automatically.
- A copy installed from voicewink.app tells DV Studio about the installation only after you accept the privacy policy in setup, not while it installs.
- The crash-report choice describes what reports contain in plainer words.
- Parakeet transcribes about 9 % faster.

## [1.117.415] - 2026-10-19

### Improved

- A discarded or cut-off AI reply now shows an amber notice instead of a red error.
- Starting the free trial, or installing from voicewink.app, now tells DV Studio so once; the updated privacy policy explains it, and you'll be asked to accept it once.

### Fixed

- An AI reply that refuses, answers or switches language instead of cleaning up your dictation is no longer pasted, with any AI provider.

## [1.116.414] - 2026-10-17

### Improved

- Express setup names the models it downloads and their sizes; AI enhancement starts off, and a switch turns it on.
- Home shows each model download with a progress bar and Cancel; a model shows as Active only once it has downloaded, and reads "Verifying…" at 100%.
- A model download started during setup keeps going after setup.
- When Parakeet can't run on a PC, the message says why and what to do.
- Local Whisper now runs on older processors without AVX2.
- The Models page says when this PC can't run a model, and offers no download for it.

### Fixed

- A model download that gets no answer from the server now retries within 30 seconds instead of sitting at 0 %, and its progress moves sooner.
- A dictation made while its model downloads shows the download's progress instead of 0%.

## [1.115.413] - 2026-10-16

### Fixed

- Metrics and time saved no longer count generated images as transcriptions.

## [1.115.412] - 2026-10-14

### Highlights

- **More on Home**: Click your hotkey to change it, see the time VoiceWink has saved you, and copy your last transcription.

### Improved

- Setup asks about crash reports; keeping a prompt log on your PC is a separate switch, off by default.
- Settings is back in the main sidebar list, Dictionary sits right after History, and the Log Viewer is back under More.
- Tooltips on icon buttons, status icons and buttons whose effect isn't obvious.
- Coloured text and icons are easier to read in both themes: links, badges and the highlighted sidebar entry.
- The Active badge on a model card is the same size as the buttons beside it.

### Fixed

- A reference photo up to 50 MB now works when generating several image versions at once.

## [1.114.411] - 2026-10-14

### Highlights

- **Express setup**: Choose a language and a hotkey, and the speech and AI models download by themselves.

### Improved

- A shorter sidebar: Settings, Metrics, License, Updates and About sit under More, and the Log Viewer opens from Settings → Diagnostics.
- The sidebar can be used with the keyboard and a screen reader.
- Audio Transcribe now accepts WMA and AAC files, and names the supported types when a file can't be used.

### Fixed

- Turning off "Mute system audio while recording" during a recording no longer leaves the sound muted.
- Muting system audio while recording keeps working after the muted speakers or headset are unplugged.

## [1.113.410] - 2026-10-12

### Improved

- OpenRouter image models now offer every ratio and size they publish, incl. 9:19.5, 20:9, 5:7, 768 and 1.5K.
- Gemini image models with thinking levels (Nano Banana 2 and 2.1) now offer a Thinking option.

### Fixed

- Images made from a reference image now keep the chosen size and the reference's shape when Aspect is Auto.
- Redoing an image from History now keeps Auto options on Auto instead of the prompt's saved ones.

## [1.112.409] - 2026-10-11

### Improved

- Nano Banana 2.1 on Gemini now offers 2K and 4K sizes and the 1:4, 4:1, 1:8 and 8:1 ratios.

## [1.111.408] - 2026-10-11

### Fixed

- An invalid transcription API key is now refused instead of saved.
- ElevenLabs and OpenAI keys limited to speech to text are now accepted.
- An invalid OpenRouter key is now refused instead of saved.
- The Models page no longer cuts off the provider name when a key is refused.

## [1.110.406] - 2026-10-09

### Fixed

- The Assistant prompt now answers the question on cloud models too, instead of repeating it.

## [1.109.405] - 2026-10-07

### Improved

- The AI provider list's "On this PC" heading is now "Local".
- After purchase, the License page has links to say how you found VoiceWink, star it on GitHub, leave a review or tell a friend.
- After about a week of use, Microsoft Store installs show a one-time link to rate VoiceWink in the Store.
- After the free trial ends, the License page has a link to say why you're not buying.

### Fixed

- Very large generated images, such as Gemini 4K, now copy to the clipboard.
- After a full disk stops a model download, Retry downloads the model once space is freed.
- Report a problem: Cancel now works while waiting for your email app.
- The Assistant prompt on built-in and local-server models now answers the question instead of repeating it.
- A Gemini API key that Google rejects is no longer saved; the previous key is kept.
- An image prompt's Gemini-only aspect ratio (such as 1:8) and model override no longer reset when Configure is reopened or saved early.
- Setup's AI step marks only the built-in model in use as Active.
- The Third-party licenses dialog no longer shows the file's maintenance notes.

## [1.108.404] - 2026-10-05

### Fixed

- A built-in AI model no longer stays on the processor after being checked while another app was using the graphics card.

## [1.107.403] - 2026-10-05

### Improved

- The AI Enhancement page now shows whether the built-in AI model runs on your graphics card.
- Built-in AI models are always listed from most to least accurate.
- Setup offers the one built-in AI model that suits your PC.
- AI model boxes are now pick-only lists; model names can no longer be typed in.

### Fixed

- Fixed crashes in the AI model lists when switching providers quickly.
- Setup no longer loses a saved API key when you change provider while a key is being checked.

## [1.106.402] - 2026-10-04

### Improved

- VoiceWink Engine is now called Built-in models, with its own card on the AI Enhancement page and in setup.
- Built-in AI models load when you choose one and when VoiceWink starts, and stay loaded.
- Built-in AI models' speed rating and "Best for this PC" now reflect how long a typical paragraph takes on your PC.
- Speed ratings for built-in transcription and AI models now fit your PC, and say when they change.
- Qwen3.5 4B is now offered on PCs with 16 GB of memory and no graphics card.

## [1.105.401] - 2026-10-02

### Improved

- VoiceWink Engine keeps its model loaded for 30 minutes between dictations instead of 5.
- VoiceWink Engine offers Qwen3.5 9B, and PCs with a 10 GB graphics card get Gemma 4 12B as their best model.
- VoiceWink Engine lists its models largest to smallest, after the one recommended for your PC.
- Models that run on your PC are now called "built-in", and VoiceWink Engine's messages speak of AI enhancement.
- VoiceWink Engine rates each downloaded model's speed on your PC and stops recommending one that is too slow.

### Fixed

- PCs with built-in graphics are no longer told to use VoiceWink Engine's largest models.
- Built-in Whisper models now recognise the spoken language when Language is set to Auto.
- Report a problem keeps text in any language, such as Chinese, in the email.
- The System default microphone now follows the default device chosen in Windows Sound settings.
- The first dictation into a newly opened Edge page is pasted instead of left on the clipboard.

## [1.104.400] - 2026-09-30

### Highlights

- **Filler sounds removed in every language**: Sounds like "uh" and "hmm" are removed, not only in English.

### Improved

- AI enhancement's built-in engine is now called VoiceWink Engine, leads the provider list, and is the default on new installs.
- VoiceWink Engine's models are picked and downloaded right in the Text Enhancement card, with the best model for your PC first.
- VoiceWink Engine models show their names, not file ids, in every model list and in History.
- The Log Viewer has a search box (Ctrl+F) that searches all saved logs.

## [1.103.399] - 2026-09-30

### Highlights

- **AI enhancement on this PC**: Choose "On this PC" as the provider and download a model. No API key needed.

### Improved

- When the local speech engine or your local AI server fails, for example after a graphics driver update, VoiceWink retries once by itself.
- A generated image is always copied to the clipboard and never pasted for you; paste it with Ctrl+V.
- Edits to the Generate Image prompt's title, text or trigger words are reset once.

## [1.102.398] - 2026-09-28

### Improved

- Local server: when Ollama runs your model on the processor, VoiceWink offers to switch it to your graphics in one click.
- Updates download only what changed, so they are much smaller.

### Fixed

- Redo with another model now uses the whole dictation, not only its first paragraph.

## [1.101.396] - 2026-09-28

### Improved

- AI cleanup handles short spoken commands more reliably.

### Fixed

- Local server: when the model answers instead of cleaning up, your own words are pasted.

## [1.100.395] - 2026-09-27

### Improved

- Ollama: the model loads while you speak and stays loaded for 30 minutes.
- Local server: more time to answer.
- Local server: a server that is not running now shows a short message on the recorder.
- Local server settings suggest models, and say when Ollama is running on the processor.

### Fixed

- Security fixes for downloads, server responses, automatic paste, and CSV exports.

## [1.99.394] - 2026-09-24

### Highlights

- **Use your own AI server**: AI Enhancement works with Ollama, LM Studio, or any OpenAI-compatible server.

### Improved

- A copy installed from the Microsoft Store now tells DV Studio so once; the updated privacy policy explains it, and it stays off while automatic update checks are off.

## [1.98.393] - 2026-09-23

### Fixed

- The recorder pill no longer flashes the red recording dot before showing "Done".

## [1.97.392] - 2026-09-22

### Improved

- About: third-party licenses now open inside VoiceWink instead of in Notepad.
- Transcribe File: the Copy button now shows "Copied" on the button itself.

## [1.96.391] - 2026-09-21

### Fixed

- Image generation: fixed a dropdown rendering defect when returning to Auto.

## [1.95.390] - 2026-09-20

### Fixed

- Image generation: redoing an image from History no longer leaves two aspect ratios looking selected, and Auto stays selectable.

## [1.94.389] - 2026-09-19

### Fixed

- Image generation: choosing Auto no longer leaves its box blank.

## [1.93.388] - 2026-09-19

### Improved

- Delete all my data: a partial failure now names what remains, and Delete everything can be tried again.

### Fixed

- Image generation: the Aspect ratio, Size, Quality and Versions boxes keep showing the value you picked, and an Auto you chose survives a model switch.
- Delete all my data now removes the Parakeet model files too.

## [1.92.387] - 2026-09-18

### Improved

- The Privacy Policy's website section now names the source tag a link from the app or the Store listing carries; the app asked you to accept that update once.

## [1.91.386] - 2026-09-18

### Improved

- The Privacy Policy's website section now describes the page beacon on voicewink.app and how to opt out of it; the app asked you to accept that update once.

## [1.90.385] - 2026-09-17

### Improved

- A model download refused for lack of disk space now says so, instead of "Download failed. Please try again."
- A recording that cannot download its model for lack of disk space now says so.
- A stuck image generation now gives up after 5 minutes instead of 10.

### Fixed

- Whispered dictation is no longer rejected as "No speech detected" with Parakeet, and far less often with other models.
- A model download that fails because your disk is full now stops immediately instead of retrying, and keeps what it already downloaded.
- An image generation that times out no longer fills the log viewer with technical detail.
- A model download that hits a flaky connection no longer fills the log viewer with technical detail.

## [1.88.383] - 2026-09-16

### Improved

- AI cleanups can run longer before they reach a model's output limit.
- Metrics: time saved is now based on 40 words per minute of typing, and the page says so.

### Fixed

- An AI cleanup cut off at the model's token limit now gives you the complete transcript and says so, instead of text that stops mid-sentence.

## [1.87.382] - 2026-09-15

### Highlights

- **First public release**: The signed installer at voicewink.app, with the free 7-day trial on first run.

## [1.86.381] - 2026-09-14

### Improved

- About → Support: a "Suggest an improvement" button opens a pre-addressed email.
- Report a problem: the email ends with the VoiceWink version.
- About: a "Third-party licenses" link opens the bundled licence notices.

## [1.85.380] - 2026-09-13

### Highlights

- **Edit word replacements in place**: The pencil on a row loads it into the boxes above, then Save or Cancel.

### Improved

- Problem reports that include logs now carry a redacted prompt summary (text replaced by its length); the full prompt log stays opt-in.
- The setup wizard's "Help improve VoiceWink" choice now also switches the full prompt log on or off; image prompts stay a separate opt-in in Settings → Diagnostics.
- The Dictionary page's two descriptions are shorter.
- History is no longer deleted automatically after 7 days by default; the auto-delete option is still available in Settings.
- The setup wizard's summary now lists minimize-to-tray, crash reports and the update choices, and says when AI enhancement is on without an API key or model.
- The setup wizard's hotkey step explains Instant recording, and "Send Enter after paste" now says that it sends the message in chat apps.
- The log opens each session with the app version, Windows version, architecture and the main settings, and problem reports include the same summary.

### Fixed

- A model name typed into the AI Enhancement model box no longer appears in VoiceWink's own log lines unless it looks like a model id; provider error responses and the opt-in full prompt log are unchanged.
- Word Replacements: a rule switched off dims immediately instead of after leaving the page.
- Word Replacements: the edit row keeps its buttons on the card and the list shows the whole original before trimming.
- App Modes keep the enhancement you chose for them; it no longer resets to the default when VoiceWink starts.
- The Cerebras model list no longer offers gemma-4-31b, which Cerebras stopped serving.
- Filler-word removal no longer deletes real words from Dutch, German and French dictation ("er", "eh", "ah"), and is skipped entirely when a non-English language is selected.
- "Reset all settings" now says what it keeps, and restores Right Ctrl (not Right Alt) as the recording hotkey on keyboards that use AltGr.
- Rerunning the setup wizard now updates the AI Enhancement switch on its page.
- "Verbose debug logging" in the Log Viewer now writes debug-level detail to the log, and covers startup too.
- Deleting all history no longer deletes the log files.
- The crash-report choice takes effect immediately, in the setup wizard and in Settings.

## [1.84.379] - 2026-09-13

### Improved

- The Dictionary starts with VoiceWink's own names — the product, the providers, the local models — and three spelling fixes ("voice wing" → VoiceWink, "DeepGram" → Deepgram, "parkit" → Parakeet); remove any you don't need and they stay removed.
- OpenAI's gpt-image-2.5 Flare and Sunburst now offer the 1K/2K/4K sizes and the 2:1, 1:2 and 9:21 ratios, like gpt-image-2.
- Image options now use each provider's own names: quality reads Low / Medium / High / XHigh / Max (XHigh and Max are new, gpt-image-2.5 only; the old Maximum tier is now High and still sends the same value) and the smallest size reads 512 instead of 0.5K.

### Fixed

- The AI-enhancement model list no longer offers OpenAI's gpt-live-1, a voice-session model that cannot enhance text.

## [1.84.378] - 2026-09-13

### Improved

- Public releases now have a page on GitHub with these notes and the signed installer to download.
- Home shows how long your free trial has left; the last three days turn amber.
- After the free trial ends, the first blocked recording opens the License page for you, and clicking the recorder pill opens it.
- The re-enhance dialog suggests Qwen 3.8 for Cerebras; Gemma 4 no longer works there, so pick another model if you had it selected.

### Fixed

- AI enhancement asks reasoning models to answer directly instead of thinking at length, which ends the occasional "No answer: token limit" on Cerebras.

## [1.83.377] - 2026-09-11

### Improved

- Send Enter after paste is on by default; switch it off in Settings if you want the caret to stay on the line.
- The License page now names this device, so support can free the right seat when a device dies.

## [1.82.375] - 2026-09-11

### Improved

- Your license key is re-checked online once after this update, before recording continues.
- Send Enter after paste is now off by default; switch it on in Settings if you use it for chat apps.

## [1.80.373] - 2026-09-09

### Improved

- Clearer message when an AI model stops before answering.
- License page: the key box shows your stored key (masked) instead of a sentence above it.

## [1.79.372] - 2026-09-09

### Improved

- License page: when a license has been disabled, the page shows which (masked) key it was.

### Fixed

- Light theme: amber warning and advisory text across the app is now readable (it was too faint).

## [1.78.371] - 2026-09-08

### Improved

- Privacy Policy: the third-parties section no longer reads as if license checks only happen with cloud features (you will be asked to accept it once).
- License page: the check button is a refresh icon beside the status, and the result shows on that line without moving the card.
- A disabled license's status chip reads DISABLED.
- Setup wizard: shorter free-trial text; License page: Start free trial sits between Activate and Buy, and the trial length is stated once.

### Fixed

- Restoring the window no longer adds a second taskbar icon beside the pinned one (if you still see two, unpin and pin it again).

## [1.78.370] - 2026-09-07

### Improved

- The license is also re-checked with the server about once a day while VoiceWink stays open.
- The free trial is 7 days, and deleting the app's data no longer restarts it.
- Activating a key does not end the free trial; deactivating returns to the days that were left.
- After a check, the License page says what the license is now.
- "Check now" is the first button on every License panel, and button rows wrap instead of clipping in a narrow window.

### Fixed

- Starting the free trial in the setup wizard takes one click after a failed key entry.
- A recording blocked after the trial says the trial has ended.

## [1.77.369] - 2026-09-06

### Highlights

- **Simpler free trial**: It no longer needs a key or an email.

### Improved

- The license is re-checked with the server on every start after setup is complete.

## [1.76.368] - 2026-09-05

### Improved

- The License page's key form is one row of buttons, with the free-trial-key hint always shown.

### Fixed

- A license key disabled in the Lemon Squeezy dashboard is now recognised on the next check instead of staying active.
- The License page no longer carries a refused activation's warning onto the tryout card, and a failed check now reads in red.
- License warnings and the status chip are readable in the light theme.

## [1.75.367] - 2026-09-05

### Improved

- On a PC with two graphics cards, local models now use the dedicated one instead of whichever Windows lists first.
- The GPU acceleration row names the graphics card the selected model is running on.

## [1.74.366] - 2026-09-04

### Improved

- "Check now" on the License page now tells you what happened, including when it couldn't reach the license server.

### Fixed

- The License page keeps itself up to date instead of showing a state the app has already moved on from.
- Trying VoiceWink without a key is no longer offered on a machine that is already doing so, and that screen now has a way back.
- An expired license key says when it expired, and the status badge agrees with it.
- Several License page messages no longer give a reason the app cannot actually know — being offline, needing to reconnect, or why a key was refused.
- Smaller License page fixes: the disabled-key screen can look up a lost key, the device count no longer reads zero on the machine you just activated, and every Buy button shows where it goes.

## [1.73.365] - 2026-09-04

### Improved

- Local models switch to the processor when the GPU check finds your graphics card too slow.
- The GPU acceleration row confirms when the selected model is running on your graphics card.
- The GPU acceleration row says when your graphics card is being checked, and clears its warning the moment you switch it off.

### Fixed

- Whisper no longer transcribes on a graphics card that failed its check; the recording is kept so you can retry on another model.
- The GPU acceleration warning now shows only when it affects the model you have selected.

## [1.72.364] - 2026-09-04

### Improved

- The GPU acceleration switch moved from Settings to the Models page, above the local models it speeds up.
- Setup wizard: the license step keeps its layout when you go back, leads with trying VoiceWink without a key, and shows a Buy button; an expired trial key now leads with Buy on the License page.
- Flipping GPU acceleration now offers to restart VoiceWink so the change applies right away; a restart is refused while a recording or transcription is running.
- If you have crash reporting switched on, a failed graphics-card check now reports your graphics adapters and their driver versions, so a faulty driver can be identified and worked around.

## [1.71.363] - 2026-09-03

### Improved

- GPU acceleration is checked with a short test clip at start-up; a graphics driver that produces no text is bypassed and local models run on the processor instead.
- A local model that returns no text on the graphics card is retried on the processor, which VoiceWink then keeps using until GPU acceleration is switched off and on again.
- After a graphics driver update, GPU acceleration is tested again at the next start on its own, instead of waiting for the next VoiceWink update.

### Fixed

- A short recording that captured only silence is treated as no speech instead of restarting the microphone stream; only repeated silent recordings still trigger the restart.

## [1.70.362] - 2026-09-03

### Improved

- Report a problem: if your email app rejects the report, you can now try again before attaching the file yourself
- The log now records which GPU each local speech model is running on
- The GPU acceleration setting shows off and greyed out, with the reason, on a PC that has no GPU driver VoiceWink can use
- Settings now says when local Whisper models are running on the CPU because GPU support could not start on this PC

## [1.69.361] - 2026-09-02

### Improved

- Models page: local models now show GPU speed stars when GPU acceleration is active, CPU speed stars otherwise
- Setup wizard: the license step now separates the free 7-day trial key from trying without a key, and no longer mentions signing up

## [1.68.360] - 2026-09-02

### Highlights

- **Faster with your graphics card**: Local Whisper models use it when available, much faster on capable machines, and fall back to the processor otherwise.

### Improved

- Parakeet transcription now also uses your graphics card when available — several times faster decoding, automatic fallback to CPU otherwise
- The first dictation after installing no longer pays a one-time GPU preparation delay — it now runs in the background at startup
- New setting: GPU acceleration (on by default, under Settings → General; takes effect at next start)

## [1.67.359] - 2026-09-01

### Improved

- Parakeet transcribes a bit faster on PCs with more than four processor threads
- Whisper Large V3 Turbo now shows the same accuracy rating as Medium
- The larger local Whisper models transcribe noticeably faster
- Parakeet now shows a five-star speed rating

### Fixed

- Fixed Parakeet sometimes returning nothing for a very short dictation
- Fixed local Whisper occasionally repeating a sentence

## [1.66.358] - 2026-08-31

### Highlights

- **Two-key hotkeys**: Use combinations such as Ctrl+Space, so AltGr stays free for typing € and @.

### Improved

- On keyboards where Right Alt types characters (AltGr), the setup wizard now suggests Right Ctrl as the recording hotkey
- Hotkey menus and warnings now use friendly key names like "Right Alt" and "Ctrl + Space", with Space, letters and digits in their own sections
- Local Whisper models now show a more realistic speed rating on the Models page
- Accuracy ratings on the Models page now come from real measurements - two models changed rating
- Speed ratings for cloud models now come from real measurements - they all rate equally fast

### Fixed

- Steadier recording waveform: the bars no longer go flat in the pauses between words.

## [1.65.357] - 2026-08-29

### Fixed

- Fixed: a Bluetooth headset could stay muted for calls after dictating

## [1.64.355] - 2026-08-29

### Improved

- Speech-model downloads now come from VoiceWink’s own server; the privacy policy was updated to match, so you’ll be asked to accept it once

### Fixed

- Fixed: very quiet recordings could come back empty from a cloud transcription provider
- Speaking faintly against loud background noise is less likely to be discarded as “No speech detected”

## [1.63.354] - 2026-08-26

### Improved

- The recording waveform now follows your voice at any microphone level: it rests when you are not speaking, moves while you are, and stays small when the level is too low to transcribe

### Fixed

- Quiet dictation is no longer thrown away — speaking softly, or with your microphone turned down, used to come back as “No speech detected”
- Fixed: a microphone that stopped delivering sound was reported as “No speech detected”; VoiceWink now says so plainly and recovers on its own
- Fixed: the “selected mic unavailable” warning was hard to read on top of the live waveform

## [1.62.353] - 2026-08-25

### Improved

- The old Parakeet engine's leftover files are now removed automatically once the new engine has delivered a transcription

### Fixed

- Fixed: sending a problem report could close VoiceWink instead of opening your email
- Fixed: the faster Parakeet engine never started on installed builds — dictation quietly used the older, slower one, and a brand-new install could not transcribe locally at all

## [1.61.352] - 2026-08-24

### Highlights

- **Parakeet is far more accurate**: Far fewer dropped words and sentences. The model updates itself with a one-time 940 MB background download, and the Models page then offers to remove the old files.

### Improved

- Updated privacy policy wording about local speech-model downloads; you'll be asked to accept it once

## [1.60.351] - 2026-08-23

### Improved

- The recorder pill now clears after 10 seconds instead of 15; errors still stay until you dismiss them
- Corrected the Lemon Squeezy name in the app and legal documents; the updated legal text asks for one re-acceptance

### Fixed

- Fixed the taskbar icon turning into a blank Windows icon after reopening the window from the system tray
- Fixed dictated text being pasted twice into slow-responding apps

## [1.59.350] - 2026-08-22

### Improved

- Updated license agreement and privacy policy (now lawyer-reviewed); you'll be asked to accept them once
- Report a problem now explains it when your email app can't take the attachment automatically

### Fixed

- Starting an image generation now shows its progress right away instead of waiting behind a retry message
- History keeps your place when a new transcription arrives instead of jumping back to the top

## [1.58.349] - 2026-08-17

### Improved

- The prompt trace now shows which language was used and why

## [1.55.345] - 2026-08-17

### Improved

- Redo no longer presses Enter, so a corrected message is never sent without you reading it

### Fixed

- Redo now pastes into the text box you dictated into, instead of falling back to the clipboard
- The microphone picker in Settings no longer squeezes its description into a narrow column
- Dictation started while a model or retry dialog is open is copied to the clipboard instead of being typed into VoiceWink

## [1.54.344] - 2026-08-15

### Fixed

- Parakeet no longer drops the final word of some dictations

## [1.53.342] - 2026-08-13

### Improved

- The mini recorder now says "Enhancing…" for the whole enhancement, instead of swapping in a stop-button hint partway through.

## [1.53.341] - 2026-08-10

### Improved

- The mini recorder now says "Done" when your text or image is pasted.

## [1.53.339] - 2026-08-09

### Highlights

- **Automatic updates**: VoiceWink can install updates on its own. On by default, and never while you are recording, transcribing or generating an image.

### Improved

- Onboarding now asks whether VoiceWink should check for and install updates automatically.

## [1.52.337] - 2026-08-08

### Improved

- Quiet audio files now get the same volume boost as quiet recordings before transcription.
- Download and Audio Transcribe buttons now turn into Cancel while working, instead of sitting greyed out beside a separate cancel button.
- Onboarding no longer shows the Terms and Privacy step once you have already accepted them.
- Onboarding now offers local transcription first and selects it by default.
- Onboarding's startup step now also offers "Minimize to tray".
- Transcription model names appear in plain language; an unrecognised selection now says so instead of showing a file name.
- Onboarding's download step now explains its recommendation for your chosen language.
- The unsupported-language warning no longer suggests auto-detect will cope, and during onboarding it names the model to download.
- The recorder now warns within seconds if the microphone stops mid-recording.

### Fixed

- Fixed: starting a recording twice in quick succession could silently record nothing.
- Fixed: a recording started right after a slow one could be cut short.

## [1.51.336] - 2026-08-06

### Fixed

- Fixed: long recordings could stop partway through when transcribing with a local Parakeet model.
- Fixed: quiet recordings could transcribe as empty or incomplete with the Parakeet model.
- Fixed the app taking minutes to become responsive when launched right after a Windows restart.

## [1.50.335] - 2026-08-05

### Highlights

- **Recording starts instantly**: Instant recording is on by default and keeps the microphone ready. Turn it off in Settings → Audio to release it between recordings.

## [1.43.334] - 2026-08-05

### Improved

- Local models now say which engine they run — "Parakeet" and "Whisper Tiny/Base/Small/Medium/Large V3 Turbo" — with Parakeet first and the Whisper models largest first.
- Settings is reorganised: a General section at the top, Data Management split into History cleanup, Your data and Settings backup, and the prompt, recording and crash-report options moved to a new Diagnostics section — so the Log Viewer shows the log again.
- The image model list opens instantly, plus smaller fixes and polish.

### Fixed

- Recordings are filtered before being converted, so high-frequency sound no longer folds down into the speech range.

## [1.42.333] - 2026-08-04

### Highlights

- **Parakeet (Fast Multilingual)**: A new local model, roughly 15× faster than the previous default on the processor. New installs start on it.

### Improved

- The English-only local models are gone; if you used one you now use its multilingual version. Local model files VoiceWink no longer supports are deleted, freeing the space they used.
- The Models page now tells you when the selected model cannot transcribe your chosen language, instead of silently detecting it.

### Fixed

- AVIF reference images, a fixed crash in the image options dialog, correct clipboard copying for non-PNG images, and smaller display fixes.

## [1.41.332] - 2026-08-03

### Highlights

- **OpenAI GPT Transcribe**: More accurate than GPT-4o Transcribe and cheaper per minute. Your dictionary and trigger words can be sent to OpenAI for better recognition.
- **Choose your microphone**: Pick it in Settings → Audio. If it is unavailable, the system default is used for that recording.
- **Better cleanup prompts**: Misheard words are corrected, spoken punctuation becomes real marks, numbers and dates are written normally, and long dictation comes back in paragraphs without placeholders. The E-mail prompt adds a greeting and closing only when requested.

### Improved

- Compact versions of the Small, Medium, Large V3 and Large V3 Turbo local models — same models, roughly a third of the download.
- Very soft and whispered recordings are boosted automatically so speech recognition can hear them.
- A dictation that fails while connecting on a weak network now retries once automatically instead of asking you to tap Retry.
- The recorder shows "Starting…" while the microphone opens, and recording begins a little sooner.
- Every cloud provider now has a "Get API key" link, model lists carry short guidance, and the mini recorder's colours match its state — plus smaller fixes and polish.

## [1.34.331] - 2026-07-31

### Improved

- Tidier Gemini, OpenRouter and Cerebras model lists, with Gemma models now offered.

### Fixed

- The recorder now tells you when enhancement could not run because no model or an unsupported model was selected, instead of quietly pasting the raw transcription.
- Fixed a crash after saving an API key or switching AI providers quickly.

## [1.34.330] - 2026-07-30

### Highlights

- **Paste reliability**: VoiceWink checks that your text arrived, retries when it did not, and shows a warning when a paste fails. Works in Claude and WhatsApp too.

### Improved

- Right-click the mini recorder to hide it while a long job finishes; restore it from the tray.
- The mini recorder is kept out of screenshots and screen recordings by default.
- A rejected license check now stops recording instead of continuing on the last successful check.
- Clearer license wording, refreshed default models, and smaller fixes.

### Fixed

- Switching to another text field at the last moment no longer pastes into the wrong one, and an unresponsive app can no longer grab focus seconds after a paste.

## [1.34.329] - 2026-07-27

### Improved

- Prompt and output logging is now available in every build (off by default), and problem reports can include prompt logs and kept audio recordings.
- New option to keep audio recordings for 7 days for debugging.
- Clearer provider error messages in the mini recorder.

## [1.33.328] - 2026-07-26

### Improved

- Set the speech recognition language per AI enhancement — a translation prompt can carry its own source language.
- Mini-recorder messages now say what happened to your text ("Text pasted", "Enhancement timed out — pasted transcription").
- The delete-history dialog explains exactly what is removed and what is kept.

### Fixed

- The Models page notices Whisper files deleted from disk instead of pretending they are still installed.

## [1.33.327] - 2026-07-25

### Improved

- Shorter, plainer status messages in the mini recorder.

### Fixed

- Transcription errors now name the real cause instead of blaming your connection or your API key.

## [1.33.326] - 2026-07-24

### Fixed

- Smaller fixes: pages no longer jump back to the top when a button refreshes them, the amber Retry pill no longer reappears endlessly, and no-speech detection is hardened against a rare crash.

## [1.33.325] - 2026-07-24

### Highlights

- **Back up your settings**: Export and import a file in Settings → Settings backup, excluding API keys, license and device-specific state.

### Improved

- The default local transcription model is now Small (was Base) for better accuracy.
- A new Enable Dictionary switch, a choice of whether minimizing hides to the tray, and smaller fixes.

### Fixed

- Near-silent recordings no longer paste hallucinated text ("Thank you.", etc.) — real voice-activity detection screens recordings, and a blocked recording offers Retry instead of being discarded.
- Updated the bundled SQLite database engine to fix a security vulnerability (CVE-2025-6965).

## [1.33.324] - 2026-07-19

### Improved

- Deleting an enhancement that an App Mode uses now warns you first and names the affected App Modes.
- Adding a prompt or an App Mode opens its editor immediately instead of appending a blank one to the list.
- Updated builds refresh the built-in prompts and App-Mode presets when they have been improved; your own custom prompts are kept.

### Fixed

- Smaller fixes and polish.

## [1.33.323] - 2026-07-18

### Improved

- Prompt trigger words are recognised far more reliably, including when the transcription adds punctuation ("Hey, assistant.").
- Many more Dictionary words now reach the recognizer in each dictation.
- New application icon, plus smaller fixes.

## [1.32.322] - 2026-07-18

### Highlights

- **Retry a lost dictation**: "No speech detected" keeps the recording, so you can switch the transcription model and try again.

### Improved

- Dictionary words now improve Deepgram transcription automatically, and ElevenLabs transcription via an opt-in toggle (ElevenLabs bills keyterms at +20%).
- Improved built-in prompt templates, and ElevenLabs Scribe v1 selections now use Scribe v2.

### Fixed

- Dictations keep their language through enhancement unless the prompt itself translates, and cleanup prompts no longer answer questions you dictate.

## [1.31.321] - 2026-07-17

### Fixed

- AI enhancement no longer pastes a reasoning model's internal thought process.
- Push-to-talk no longer stops working after a recording is stopped from the pill, tray, or main window.

## [1.31.320] - 2026-07-17

### Fixed

- Various improvements and bug fixes.

## [1.23.284] - 2026-06-13

### Highlights

- **Export or delete your data**: Export my data, Delete transcription history, and Delete all my data (Settings → Data Management).

### Improved

- In-app About card and a "What's new" dialog after updates.

## [1.23.283] - 2026-06-12

### Fixed

- Starting a free trial no longer leaves the License page stuck on the key-entry form.

## [1.23.281] - 2026-06-03

### Improved

- VoiceWink checks for updates after launch and daily, with a dot on the Updates sidebar entry.

## [1.23.280] - 2026-05-30

### Improved

- Internal release-pipeline, installer, and packaging improvements.
