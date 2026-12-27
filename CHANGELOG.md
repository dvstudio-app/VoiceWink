# Changelog

The user-visible changes in each VoiceWink release, newest first — highlights only, in plain
language. Minor fixes are grouped into one closing line per release.

For the complete release history and earlier versions, see
https://github.com/dvstudio-app/VoiceWink/releases.

<!-- Format note (maintainers): keep the version headings in exactly their current shape, and
     keep the Unreleased heading at the top - scripts/bump-version.ps1 rolls that section on every
     bump, and the in-app What's-new dialog parses these headings. The script decides the section
     has content by looking for bullet lines, not for sub-headings. Bullets render verbatim in
     that dialog, so keep them short. Putting a sidebar page's name in bold in one bullet gives that
     release a "Show me" button under it, which opens the page (the first such bullet counts).
     Do not repeat a literal version heading anywhere in this
     preamble (this comment included): the roll finds the Unreleased section with a plain substring
     search, so an earlier copy of that heading text silently captures it and the release ships
     without a changelog entry. -->

## [Unreleased]

## [1.141.445] - 2026-12-27

- Set a hotkey by clicking it and pressing the new one; the lists are behind the arrow beside it.
- A new optional hotkey in Settings switches between the languages in My languages on Models; the pill shows which one is in use.
- The API key boxes now have an X that empties them.
- When an API key cannot be checked, setup and the Models page now say why.
- A good API key is no longer called invalid when the provider blocks your network, for example a VPN.
- Settings has a new search box that finds a setting on any page and takes you to it.
- Four rarely changed settings, such as the clipboard restore delay, are now under Advanced at the bottom of Settings.
- Some messages on Transcribe File, in Report a problem and in Correct a word now link to the setting or page they mention.
- Image generation now has its own switch on the AI Enhancement page. It starts off unless you have used it.
- Home now says which steps changed the text of your last dictation, and can show the original.
- The recorder pill and History now tell you to check the numbers when an AI clean-up or translation may have changed one.
- Some labels and messages now use plainer words, such as "Label speakers" on Transcribe File.
- Home and the tray menu now show the language the speech model used for your last dictation, when it is known.
- Transcribe File now has the same name in the sidebar and on its page, and titles and buttons use capitals more consistently.
- A mouse's Back or Forward button can now be a hotkey.
- Settings can now check the connection to the addresses VoiceWink uses, with a list to copy for your IT team.
- The About page now links to a page for IT teams.
- You can now import your word list from Handy on the Dictionary page.
- New on the Dictionary page: snippets. Say only a trigger phrase, such as "my address", to paste a saved text.
- Retry now shows the download progress when the speech model has to be downloaded first.
- Time saved is now marked as an estimate. If most of your text has no spaces between words, Home shows your number of dictations instead.
- History now says how long it is kept, with a link to the auto-delete setting.
- History has a new button that shows the preview beside the list instead of below it.
- History now shows "On this PC" on new dictations that used only built-in models.
- Report a problem: the email now keeps the line breaks in your description.
- Report a problem: pressing Enter on a link no longer opens the email too.
- Report a problem: the email no longer opens after you press Cancel while it is being prepared.
- "Correct a word" always opens with the cursor in the box to type in.
- Long text in dialogs, History and the Log Viewer can now be scrolled with the keyboard.
- A model download that you cancel, or that stops when you change the language in setup, now usually continues where it stopped.
- Transcribe File now says when parts of the audio weren't transcribed, and lets you run the file again.
- Models and AI Enhancement now say so when an Ollama model sends your text to Ollama's cloud.
- The Log Viewer keeps showing new lines after midnight.
- Home and setup now say how to cancel a recording with Esc.
- VoiceWink now plays a sound when something fails (Settings → Sound feedback).
- Pressing the hotkey while the last dictation is still processing now shows a message.
- A dictation keeps the Whisper model it started with when you switch models or transcribe a file during it.
- Activating a license behind a web filter no longer gives a false device warning.
- VoiceWink now says when your settings could not be read and changes are not being saved.
- An **App Mode** rule can now say "No enhancement": dictation in that app is not rewritten, not even after a trigger word.
- Deleting an App Mode rule now asks first.
- The License page now thanks you when you activate a license, with a link to tell a friend.
- Setup's option cards now show all their text at larger Windows text sizes.
- Home now shows your last transcription after a restart or an update.
- In a narrow window, the Save button and status beside an API key are no longer cut off.
- AI Enhancement now says when it can't reach the AI provider, instead of showing a Windows error.
- Transcribe File: a file too large for your cloud provider can now be transcribed with an installed local model.
- During a dictation's AI rewrite, the recorder's stop button is now a skip button: "Paste without AI".
- Creating an image no longer replaces your last transcription on Home.
- Clearer wording for "Delete all data" in Settings.
- The Updates page no longer shows technical error text when a check or an update fails.
- Settings → Your data now shows how long logs are kept, with a button to clear them.
- Export CSV in History now opens the same save window as the other exports.
- Built-in AI models now accept text about twice as long as before.
- When a company proxy or web filter may be blocking an address, error messages now name it.
- AI Enhancement now folds its model and API key settings into one line once a model works.
- Enhancement cards now show Activate, Try and Edit, with the other buttons under More.
- What's new can now take you to a new feature, with a "Show me" button.
- The tray icon's tooltip now names a new recording hotkey right away.
- VoiceWink's window no longer freezes on a slow disk while a built-in AI model or Parakeet starts.
- First setup: pressing Enter to continue no longer cancels a running model download.
- You can now dictate again right after cancelling a Whisper transcription with "My languages" set.
- "Copied." in Report a problem, and the results in Correct a word and Try an enhancement, now scroll into view.
- The sidebar no longer cuts off page names at larger Windows text sizes.
- You can now install a speech or built-in AI model from a file you downloaded yourself.
- In a narrow window, several pages no longer cut off text and buttons.
- The New image form now also works after a dictation made while it was open.
- Home and the tray icon's tooltip now say when your speech model can't run on this PC.

## [1.140.444] - 2026-12-23

- Local only switch in Settings: blocks cloud speech, cloud AI and image generation.
- AI Enhancement now says what can still run AI while its switch is off.
- Help is now in the tray menu and on the About page.
- Models, AI Enhancement and setup now link to the API key setup guide.
- A dictation too long for Groq or OpenAI is kept for Retry instead of being uploaded, and the timer turns amber past the limit.
- New in the tray menu: say how to change your last dictation, and copy the new version.
- Translation enhancements now take any language you type.
- Home shows the speech model, language, microphone and AI prompt in use. Click one to change it.
- After you cancel a speech model download, setup and Home let you restart it or use a model you already have.
- App Mode: pick a running app instead of typing its file name.
- App Mode shows which rule wins when two cover the same app, and where a rule last applied.
- Home offers App Mode's ready-made rules for the apps you have installed, in one click.
- Local Whisper models no longer lose speech after a long silence.
- Connects on company networks where the proxy asks for your Windows login.
- The last failed dictation's recording is kept until a later dictation succeeds, so you can still retry it.
- Screen readers announce when VoiceWink is transcribing, enhancing or done, and read its messages.
- Screen readers can jump between titles and read star ratings as numbers.
- When VoiceWink can't confirm a paste, the recorder pill has a Done button.
- Home and the tray menu show whether your last dictation was heard, rewritten and pasted.
- Automatic updates wait while a failed dictation can still be retried.
- Cloud transcription uploads about half the data, so longer dictations fit Groq's and OpenAI's size limit.
- Detailed 8K images from Gemini no longer fail as too large.
- New "My languages" option on Models: choose up to three, and auto-detect with Whisper or Deepgram picks only from them.
- Start or end a dictation with "format as an email", "format as a chat message" or "format as a coding prompt" to use that enhancement once.
- "Run AI again" now lets you choose the enhancement.
- Try an enhancement on a sample sentence, from its card on AI Enhancement.
- With Groq, a long silence at the end of a recording is no longer uploaded.
- The crash notice on Home now appears only after VoiceWink itself crashed or froze.
- Transcribe Audio File: save the transcript as a text file or to History, and choose whether it's copied automatically.
- Settings are now saved even when another program briefly locks their file.
- Transcribe Audio File: run one of your enhancements on the transcript, then copy or save the result.
- The privacy policy now matches how failed recordings and the clipboard are handled; you will be asked to accept it once.

## [1.139.443] - 2026-12-22

- Check your hotkey during setup: press it once and a green tick appears.
- Quit VoiceWink from the bottom of the sidebar, or press Ctrl+Q in the main window.
- Express setup now starts the speech model download right after you pick your language.
- Whisper models transcribe faster on the processor.
- VoiceWink uses less processor power while it waits for you to dictate.
- "Buy a license" is now the main button on the License page during the free trial.
- When the browser doesn't open from Buy or another license link, VoiceWink shows the address with a Copy link button.
- Running AI or transcription again on a recording no longer adds to time saved or the other totals on Metrics.
- The keyboard and Narrator now reach the filters and redo buttons in History, the model refresh in AI Enhancement and the Record button on Home.
- Narrator now reads the name of each switch, drop-down and slider in Settings.
- The Dictionary page shows whether your speech model or AI enhancement uses your vocabulary words, and puts Word Replacements first when your speech model doesn't.
- Add a vocabulary word and a replacement for how it is misheard in one step.
- The recorder pill shows how long your free trial has left, once in the last 48 hours and once in the last 24.
- The tray menu shows the time left in your free trial, with a Buy VoiceWink item.
- Saying "new line" or "new paragraph" can now add a line break without AI enhancement. Turn it on in Settings.
- After the free trial ends, opening VoiceWink from the tray or the Start menu shows the License page.
- Retry shows which app the text goes into, and suggests keeping it in VoiceWink when that isn't the original window.
- Correct a misheard word from Home or History: copy the corrected text, or save a replacement for every new transcript.
- The recorder pill now tells you when a recording is too short.
- After the free trial ends, the License page shows what a license includes.
- If a license key can't be activated, the reason now stays on the License page.
- The License page now confirms when activating a license unlocks dictation.
- With AI enhancement off, Home links to an example of what it does once you have made a few dictations.
- The Models page now tags the recommended speech model "Best for this PC", even after you have chosen one.
- File transcriptions use the model they started with, and the result names it.
- If you already have a license, you can enter your key at the start of setup.
- If VoiceWink closes unexpectedly while it has your sound muted, it asks at the next start whether to unmute.
- Clicking a "No audio" or "Microphone stopped" message on the recorder pill opens the microphone test.
- Restore clipboard now puts back what you had copied only when VoiceWink sees your text arrive, and is on for new installs.
- When AI enhancement has no model or API key, clicking the message on the recorder pill opens the AI Enhancement page.
- Deleting a History entry, vocabulary word or replacement can be undone for five seconds.
- Model descriptions, ratings, enhancement previews and other small grey text are easier to read.
- The recorder pill now shows the elapsed time once transcribing or AI rewriting takes longer than 5 seconds, and the percentage done for dictations over two minutes on a local model.
- When an AI rewrite takes longer than 5 seconds, "Keep the plain text" on the recorder pill pastes your dictation without it.
- Report a problem without an email app: open the draft in Gmail or Outlook.com, or copy the text.
- An update no longer overwrites a built-in enhancement you edited.
- Editing a built-in enhancement can save to a personal copy, which can take over its hotkey, trigger words and app modes.
- Reset an edited built-in enhancement to its default.

## [1.139.442] - 2026-12-19

- Home and the tray icon now say what dictation still needs, such as a speech model, an API key or a microphone, with a link to fix it.
- When the hotkey stops working, Home and the tray icon say so, and Home offers to restart VoiceWink.
- A notification says when VoiceWink is ready after the first speech model downloads.
- After VoiceWink closes unexpectedly, Home says so at the next start, with a link to report it.
- The Models page and setup now say whether your audio stays on this PC or goes to a provider; the active model card also says where AI text goes.
- Setup now asks whether holding the hotkey also presses Enter after pasting. On a new install it is off unless you pick it.
- Setup preselects your Windows display language and shows which languages Auto-detect covers.
- Push-to-talk no longer presses Enter after a failed or skipped AI rewrite, lost speech or a Retry: the text is pasted but not sent.
- A failed translation is no longer pasted in the original language; the transcript stays in History.
- An App Mode rule that picks a local model no longer falls back to a cloud model when that model fails to load or the app can't be identified.
- When Windows blocks microphone access, the recorder now says so instead of "Recording failed", and clicking it opens the Windows privacy setting.
- Turning on AI Enhancement with no model ready offers the built-in model for this PC, or a cloud API key.
- Clicking a recorder pill message that names the Models or AI Enhancement page now opens that page.
- The first time you close the window or minimize it to the tray, a notification says VoiceWink is still running and which key starts dictation. The tray icon's tooltip shows that key too.
- Settings and setup now say the recording mute silences PC sound, calls included. Setup has a switch to turn it off.
- Automatic updates now wait for 10 minutes without keyboard or mouse input, restart in the tray, and show What's new when you next open the window.
- If part of a dictation isn't transcribed and the paste fails, the recorder now says so, keeps the recording and offers Retry.
- An empty reply from the AI model now counts as a failed rewrite, with a warning, and Enter is not pressed.
- Quitting VoiceWink while it measures a speech model's speed no longer crashes it.

## [1.138.441] - 2026-12-12

- Tell a friend shows each way to share with its own icon.
- Clicking "Leave a review" or "Rate VoiceWink in the Microsoft Store" no longer closes VoiceWink.
- Pasting an image into Edge now preserves its transparent background.

## [1.137.440] - 2026-12-10

- Image generation now has its own API key, separate from AI enhancement. Keys you already saved carry over.
- Setup no longer shows a false install warning when VoiceWink is slow to start after installing.

## [1.136.439] - 2026-12-09

- Gemini images now default to Nano Banana 3, with sizes up to 8K and a new Format option: PNG, JPEG or a transparent background.
- Images over 50 MB, such as 8K images, can now be used as reference images.
- More Gemini image models offer the Format and Thinking options.
- Gemini's newer image models take up to 14 reference images.
- History shows every image option, the image's pixel size, and what you asked for when the model needed a different setting.
- History's CSV export includes the image options.
- History's "Load more" no longer skips rows after a failed load.
- A Retry or "Run again" dialog left open while a recording failed to start no longer runs against the wrong window.
- The License page now explains when its automatic check blocks an activation or deactivation.

## [1.135.438] - 2026-12-05

- Dictating with a speech model whose download you cancelled now says so, instead of "Transcription failed".
- Transcribing an audio file now needs a license or an active free trial, like dictation.
- Stopping the microphone test right away now says it heard too little speech, not that no sound reached VoiceWink.
- An activated license keeps working on this PC after Lemon Squeezy closes on 31 March 2027.
- Redo and Retry now need an active license or free trial, like dictation.
- A recording that fails to start no longer discards the previous recording you could Retry.

## [1.134.437] - 2026-12-01

- Image generation shows the provider's error when it gives up on a slow image, instead of retrying until a 5-minute timeout.
- The microphone test's settings link now opens your microphone's own settings page.
- The microphone test has a cleaner layout: results in a coloured box, numbered steps, and its buttons in the dialog's button row.
- Messages and confirmations share one look; delete and reset buttons are red, and Enter no longer confirms them.
- The App Mode, AI enhancement and retry forms share one layout, and screen readers name every field.
- "Delete all my data" and both "Add from template" lists now work with the keyboard and Narrator.
- The image options and backup import dialogs use the same layout, and screen readers name every field.
- What's new, Tell a friend, Restart and the other small dialogs share the same look.
- The terms and Report a problem dialogs share the same look, and screen readers name the report's fields.

## [1.133.436] - 2026-11-30

- The microphone test listens longer, so it misses cut-outs less often.
- After a passing microphone test, Home warns again if your dictations still lose speech.
- When the microphone test finds cut-outs, its first step is now turning off Windows Audio enhancements.

## [1.132.435] - 2026-11-29

- New microphone test in setup and in Settings → Audio finds noise cancellation that cuts out your speech.
- Home now tells you when your microphone keeps cutting out speech, with a link to the test.
- Windows now shows DV Studio as VoiceWink's publisher in Installed apps.
- Importing a file with no Dictionary on the Dictionary page now says there is nothing to import.

## [1.131.434] - 2026-11-23

- Run again no longer opens for a dictation you closed with the pill's ×.
- The pill now shows "Waiting for image options..." while an image prompt waits for its options.

## [1.130.433] - 2026-11-22

- AI enhancement with Gemini 2.5 Flash keeps working after Google's model change on 1 December.
- The Gemini model list for AI enhancement hides Genie 4, which cannot write text.
- New "Coding agent" enhancement: rewrites dictation as an instruction for a coding agent.

## [1.129.432] - 2026-11-16

- Built-in AI: a model file the VoiceWink server cannot deliver now downloads from Hugging Face, if it is published there.
- Built-in AI: after an update, VoiceWink offers to replace a retired model with the one recommended for this PC.
- Built-in AI: a dictation made while a model is still being checked now pastes the transcript and offers the AI version to copy when it is ready.

## [1.128.431] - 2026-11-15

- Built-in AI: added Nemotron 3.5 Bolt and Gemma 4 E4B, which replace Qwen3.5 4B and 9B as recommended models.
- Built-in AI: Qwen3.5 2B, 4B and 9B are no longer offered for download; a downloaded one keeps working.
- Built-in AI: a Qwen3.5 model in use now offers a switch to the model recommended for your PC.
- Built-in AI: the models can think before they reply (off by default; replies take much longer).
- Transcribe Audio File now shows the language beside the model.
- Transcribe Audio File now uses the speech recognition language set on the enhancement in use.
- Redo and Retry no longer open an out-of-date picker after a new dictation or a History delete.
- Editing or deleting an App Mode or enhancement from a damaged settings backup now changes only the one you picked.
- Deleting a History item now selects the one below it, or the one above if it was last.
- Dictating into a VoiceWink dialog now pastes, even if you pressed redo or Retry while it was open.
- Importing a settings backup applies it at once and says how many settings were refused.

## [1.127.430] - 2026-11-14

- The Gemini model list on the AI Enhancement page no longer shows gemini-decision-1, which can't generate text.
- If Parakeet misses part of a long dictation, the pill now says so and offers Retry.
- With GPU acceleration off, VoiceWink no longer recommends a built-in AI model too slow for your PC.
- Times in the data export's JSON files are now marked as UTC.
- History and the exports show the microphone a dictation was recorded with.
- OpenAI is retiring GPT-4o Transcribe and GPT-4o Mini Transcribe; if you use either, VoiceWink now uses GPT Transcribe instead.
- Hotkeys work again while VoiceWink's own window is in front.
- "Reset all settings" now clears an enhancement hotkey that conflicts with the default recording hotkey.
- A damaged App Mode list, such as one from a settings backup, is now kept in your settings file instead of being overwritten.
- The Dictionary now tells you when a word you add is already in the list.
- A Dictionary warning now clears as soon as your next change is saved.
- Audio Transcribe shows how long a file has been transcribing, and how much a local model has done.
- A model download that loses the network for up to a minute now carries on where it stopped.
- Enhancements and App Modes imported from a settings backup no longer revert before you restart.
- A damaged App Mode entry, such as one from a settings backup, no longer breaks your other App Modes.
- An enhancement's hotkey, removed to settle a hotkey conflict, no longer comes back.

## [1.126.429] - 2026-11-14

- A paste now tries once more when Windows briefly refuses the clipboard, instead of failing.
- In setup, double-clicking Continue without an API key no longer skips the missing-key warning.
- Exporting your data no longer freezes the window.
- History search now finds words with accented capitals, like "Über".
- A "Translate to…" enhancement whose reply comes back untranslated now shows as failed, and your own text is pasted.
- The Dictionary no longer adds a word twice when it differs only in capital letters.
- If your local AI server stops before it replies, the pill says "Local AI connection lost" within seconds, instead of "Enhancement timed out".
- Exported history now labels its timestamps as UTC.
- Leftover generated images with no History entry now go to the Recycle Bin, even with Auto-delete old transcriptions off.
- Qwen3.5 2B is no longer recommended as a built-in AI model; where no other model suits the PC, a cloud provider is recommended.
- AI Enhancement now says what each built-in AI model is recommended for.
- The built-in AI models' Accuracy stars are re-measured.
- The app now says "enhancement" instead of "prompt", except where you edit the prompt text.
- The Trigger Words dialog of an image generation enhancement now says the trigger word goes at the start.
- A damaged list of enhancements, such as one from a settings backup, is now kept in your settings file instead of being overwritten by the defaults.

## [1.125.428] - 2026-11-11

- Setup no longer finishes with AI enhancement on and no usable AI model.
- Removed filler words such as "um" no longer leave a stray comma behind.
- Filler word removal no longer capitalises words elsewhere in the text, such as "iPhone" becoming "IPhone".
- With Restore clipboard on, two pastes close together now restore what you had copied, not the first transcript.
- The Dictionary refuses a word replacement that undoes another and lists any that already do.

## [1.125.427] - 2026-11-10

- Fewer missed hotkey presses when you use touch or a pen.
- Dictating with the taskbar, tray or desktop in front no longer shows Done when nothing was pasted.
- You can now transcribe your last recording again with another model, from ↻ or the Redo last hotkey.

## [1.124.426] - 2026-11-09

- Fixed a crash when the microphone in use was unplugged or turned off.
- The recording pill now warns you when the microphone stops sending audio.
- OpenAI's gpt-image-2.6 Flare and Sunburst now offer XHigh and Max quality, the 1K/2K/4K sizes and the 2:1, 1:2 and 9:21 ratios.

## [1.123.425] - 2026-11-04

- Built-in AI models reply sooner and finish faster when they run on the processor.
- Fixed a rare crash when quitting VoiceWink.
- The main window now stops at a minimum size, so dialogs no longer cut off their buttons.
- A model download stopped by a full disk now picks up where it stopped.
- Double-clicking Continue or Back in setup now moves one step, not two.

## [1.122.423] - 2026-11-01

- On a PC with no microphone, recording now says "No microphone found" instead of "Recording failed".
- The Microphone list in Settings now updates as soon as you plug in or unplug a microphone.
- Activating on a network that silently blocks the license server now asks you to check your connection instead of warning that a device may still count against your license.
- Starting a new image right after cancelling one now shows "Generating image…" and its Stop button at once.
- If Windows doesn't show the tray icon at first, VoiceWink now tries again instead of running without it.
- The GPU line on the Models page no longer says your graphics card will be checked when VoiceWink restarts.
- Turning off GPU acceleration no longer asks you to restart when every local model already runs on the processor.
- After a failed GPU check, "Restart now" no longer brings the same dialog back.
- Uninstalling VoiceWink no longer leaves a VoiceWinkApp folder behind.
- Report a problem now says what raw prompt logs contain.
- Redo and Retry pressed while a VoiceWink dialog is open now go ahead once you close that dialog.

## [1.122.422] - 2026-10-30

- Exported history now shows how long each new recording was.
- Fixed AVIF images sometimes being unavailable as references until VoiceWink restarted.
- Changing network adapters is less likely to make your license invalid.
- If the free trial can't be saved, VoiceWink now says so instead of appearing to start it.
- Warnings that a device may still count against your license now stay on the License page until you dismiss them.
- Activating from an out-of-date License page no longer uses up a second device.

## [1.121.420] - 2026-10-27

- Cancel a recording: press Escape while holding the hotkey, press Escape twice quickly, or click × on the recorder. Nothing is transcribed or pasted.
- Automatic update checks and the daily license check now run about once a day, even on a PC that sleeps instead of restarting.

## [1.120.419] - 2026-10-26

- The time saved on Home now shows workdays, hours and minutes; a workday is 8 hours.
- License page: answer "How did you find VoiceWink?" and share VoiceWink by email, WhatsApp, LinkedIn or X.
- The privacy policy now covers your answer to "How did you find VoiceWink?"; you will be asked to accept it once.
- Move your Dictionary to another PC: Export and Import on the Dictionary page, and in Settings → Settings backup together with your settings.
- Dictionary replacements containing $ are now pasted exactly as typed.
- Dictionary replacements now match words that start or end with a symbol, such as C++ or .NET.

## [1.119.418] - 2026-10-24

- Fixed a freeze that could happen while a 4K generated image arrived.
- A chat or e-mail you dictate in another language is no longer pasted in English.
- When Parakeet's engine file is blocked from opening, the message no longer calls it damaged.
- The privacy policy now covers counting model downloads and clicks on the website's Microsoft Store and GitHub links; DV Studio cannot tell which are yours. You will be asked to accept it once.

## [1.118.417] - 2026-10-19

- Switching between All, Text and Images in History is faster.

## [1.118.416] - 2026-10-19

- The privacy policy is rewritten to be shorter and clearer; you will be asked to accept it, and the updated license agreement, once.
- Text VoiceWink pastes is no longer kept in Windows clipboard history or synced to your other devices.
- Express setup now asks whether to check for updates automatically.
- A copy installed from voicewink.app tells DV Studio about the installation only after you accept the privacy policy in setup, not while it installs.
- The crash-report choice describes what reports contain in plainer words.
- Parakeet transcribes about 9 % faster.

## [1.117.415] - 2026-10-19

- An AI reply that refuses, answers or switches language instead of cleaning up your dictation is no longer pasted, with any AI provider.
- A discarded or cut-off AI reply now shows an amber notice instead of a red error.
- Starting the free trial, or installing from voicewink.app, now tells DV Studio so once; the updated privacy policy explains it, and you'll be asked to accept it once.

## [1.116.414] - 2026-10-17

- A model download that gets no answer from the server now retries within 30 seconds instead of sitting at 0 %, and its progress moves sooner.
- Express setup names the models it downloads and their sizes; AI enhancement starts off, and a switch turns it on.
- Home shows each model download with a progress bar and Cancel; a model shows as Active only once it has downloaded, and reads "Verifying…" at 100%.
- A model download started during setup keeps going after setup.
- A dictation made while its model downloads shows the download's progress instead of 0%.
- When Parakeet can't run on a PC, the message says why and what to do.
- Local Whisper now runs on older processors without AVX2.
- The Models page says when this PC can't run a model, and offers no download for it.

## [1.115.413] - 2026-10-16

- Metrics and time saved no longer count generated images as transcriptions.

## [1.115.412] - 2026-10-14

- Setup asks about crash reports; keeping a prompt log on your PC is a separate switch, off by default.
- Home shows your hotkey under the mic (click it to change it), how much time VoiceWink has saved you, and a copy button on the last transcription.
- Settings is back in the main sidebar list, Dictionary sits right after History, and the Log Viewer is back under More.
- Tooltips on icon buttons, status icons and buttons whose effect isn't obvious.
- Coloured text and icons are easier to read in both themes: links, badges and the highlighted sidebar entry.
- The Active badge on a model card is the same size as the buttons beside it.
- A reference photo up to 50 MB now works when generating several image versions at once.

## [1.114.411] - 2026-10-14

- A shorter sidebar: Settings, Metrics, License, Updates and About sit under More, and the Log Viewer opens from Settings → Diagnostics.
- The sidebar can be used with the keyboard and a screen reader.

- New Express setup: choose a language and a hotkey, and the speech and AI models download by themselves.

- Turning off "Mute system audio while recording" during a recording no longer leaves the sound muted.

- Audio Transcribe now accepts WMA and AAC files, and names the supported types when a file can't be used.
- Muting system audio while recording keeps working after the muted speakers or headset are unplugged.

## [1.113.410] - 2026-10-12

- OpenRouter image models now offer every ratio and size they publish, incl. 9:19.5, 20:9, 5:7, 768 and 1.5K.
- Images made from a reference image now keep the chosen size and the reference's shape when Aspect is Auto.
- Gemini image models with thinking levels (Nano Banana 2 and 2.1) now offer a Thinking option.
- Redoing an image from History now keeps Auto options on Auto instead of the prompt's saved ones.

## [1.112.409] - 2026-10-11

- Nano Banana 2.1 on Gemini now offers 2K and 4K sizes and the 1:4, 4:1, 1:8 and 8:1 ratios.

## [1.111.408] - 2026-10-11

- An invalid transcription API key is now refused instead of saved.
- ElevenLabs and OpenAI keys limited to speech to text are now accepted.
- An invalid OpenRouter key is now refused instead of saved.
- The Models page no longer cuts off the provider name when a key is refused.

## [1.110.406] - 2026-10-09

- The Assistant prompt now answers the question on cloud models too, instead of repeating it.

## [1.109.405] - 2026-10-07

- Very large generated images, such as Gemini 4K, now copy to the clipboard.
- After a full disk stops a model download, Retry downloads the model once space is freed.
- Report a problem: Cancel now works while waiting for your email app.
- The Assistant prompt on built-in and local-server models now answers the question instead of repeating it.
- The AI provider list's "On this PC" heading is now "Local".
- After purchase, the License page has links to say how you found VoiceWink, star it on GitHub, leave a review or tell a friend.
- After about a week of use, Microsoft Store installs show a one-time link to rate VoiceWink in the Store.
- After the free trial ends, the License page has a link to say why you're not buying.
- A Gemini API key that Google rejects is no longer saved; the previous key is kept.
- An image prompt's Gemini-only aspect ratio (such as 1:8) and model override no longer reset when Configure is reopened or saved early.
- Setup's AI step marks only the built-in model in use as Active.
- The Third-party licenses dialog no longer shows the file's maintenance notes.

## [1.108.404] - 2026-10-05

- A built-in AI model no longer stays on the processor after being checked while another app was using the graphics card.

## [1.107.403] - 2026-10-05

- The AI Enhancement page now shows whether the built-in AI model runs on your graphics card.
- Built-in AI models are always listed from most to least accurate.
- Setup offers the one built-in AI model that suits your PC.
- Fixed crashes in the AI model lists when switching providers quickly.
- AI model boxes are now pick-only lists; model names can no longer be typed in.
- Setup no longer loses a saved API key when you change provider while a key is being checked.

## [1.106.402] - 2026-10-04

- VoiceWink Engine is now called Built-in models, with its own card on the AI Enhancement page and in setup.
- Built-in AI models load when you choose one and when VoiceWink starts, and stay loaded.
- Built-in AI models' speed rating and "Best for this PC" now reflect how long a typical paragraph takes on your PC.
- Speed ratings for built-in transcription and AI models now fit your PC, and say when they change.
- Qwen3.5 4B is now offered on PCs with 16 GB of memory and no graphics card.

## [1.105.401] - 2026-10-02

- VoiceWink Engine keeps its model loaded for 30 minutes between dictations instead of 5.
- VoiceWink Engine offers Qwen3.5 9B, and PCs with a 10 GB graphics card get Gemma 4 12B as their best model.
- VoiceWink Engine lists its models largest to smallest, after the one recommended for your PC.
- Models that run on your PC are now called "built-in", and VoiceWink Engine's messages speak of AI enhancement.
- VoiceWink Engine rates each downloaded model's speed on your PC and stops recommending one that is too slow.
- PCs with built-in graphics are no longer told to use VoiceWink Engine's largest models.
- Built-in Whisper models now recognise the spoken language when Language is set to Auto.
- Report a problem keeps text in any language, such as Chinese, in the email.
- The System default microphone now follows the default device chosen in Windows Sound settings.
- The first dictation into a newly opened Edge page is pasted instead of left on the clipboard.

## [1.104.400] - 2026-09-30

- AI enhancement's built-in engine is now called VoiceWink Engine, leads the provider list, and is the default on new installs.
- VoiceWink Engine's models are picked and downloaded right in the Text Enhancement card, with the best model for your PC first.
- VoiceWink Engine models show their names, not file ids, in every model list and in History.
- Filler sounds like "uh" and "hmm" are now removed in every language, not only English.
- The Log Viewer has a search box (Ctrl+F) that searches all saved logs.

## [1.103.399] - 2026-09-30

- AI enhancement can run on this PC: choose "On this PC" as the provider and download a model. No API key needed.
- When the local speech engine or your local AI server fails, for example after a graphics driver update, VoiceWink retries once by itself.
- A generated image is always copied to the clipboard and never pasted for you; paste it with Ctrl+V.
- Edits to the Generate Image prompt's title, text or trigger words are reset once.

## [1.102.398] - 2026-09-28

- Redo with another model now uses the whole dictation, not only its first paragraph.
- Local server: when Ollama runs your model on the processor, VoiceWink offers to switch it to your graphics in one click.
- Updates download only what changed, so they are much smaller.

## [1.101.396] - 2026-09-28

- Local server: when the model answers instead of cleaning up, your own words are pasted.
- AI cleanup handles short spoken commands more reliably.

## [1.100.395] - 2026-09-27

- Ollama: the model loads while you speak and stays loaded for 30 minutes.
- Local server: more time to answer.
- Local server: a server that is not running now shows a short message on the recorder.
- Local server settings suggest models, and say when Ollama is running on the processor.
- Security fixes for downloads, server responses, automatic paste, and CSV exports.

## [1.99.394] - 2026-09-24

- AI Enhancement can use your own AI server: Ollama, LM Studio, or any OpenAI-compatible server.
- A copy installed from the Microsoft Store now tells DV Studio so once; the updated privacy policy explains it, and it stays off while automatic update checks are off.

## [1.98.393] - 2026-09-23

- The recorder pill no longer flashes the red recording dot before showing "Done".

## [1.97.392] - 2026-09-22

- About: third-party licenses now open inside VoiceWink instead of in Notepad.
- Transcribe File: the Copy button now shows "Copied" on the button itself.

## [1.96.391] - 2026-09-21

- Image generation: fixed a dropdown rendering defect when returning to Auto.

## [1.95.390] - 2026-09-20

- Image generation: redoing an image from History no longer leaves two aspect ratios looking selected, and Auto stays selectable.

## [1.94.389] - 2026-09-19

- Image generation: choosing Auto no longer leaves its box blank.

## [1.93.388] - 2026-09-19

- Image generation: the Aspect ratio, Size, Quality and Versions boxes keep showing the value you picked, and an Auto you chose survives a model switch.
- Delete all my data: a partial failure now names what remains, and Delete everything can be tried again.
- Delete all my data now removes the Parakeet model files too.

## [1.92.387] - 2026-09-18

- The Privacy Policy's website section now names the source tag a link from the app or the Store listing carries; the app asked you to accept that update once.

## [1.91.386] - 2026-09-18

- The Privacy Policy's website section now describes the page beacon on voicewink.app and how to opt out of it; the app asked you to accept that update once.

## [1.90.385] - 2026-09-17

- Whispered dictation is no longer rejected as "No speech detected" with Parakeet, and far less often with other models.
- A model download that fails because your disk is full now stops immediately instead of retrying, and keeps what it already downloaded.
- A model download refused for lack of disk space now says so, instead of "Download failed. Please try again."
- A recording that cannot download its model for lack of disk space now says so.
- A stuck image generation now gives up after 5 minutes instead of 10.
- An image generation that times out no longer fills the log viewer with technical detail.
- A model download that hits a flaky connection no longer fills the log viewer with technical detail.

## [1.88.383] - 2026-09-16

- AI cleanups can run longer before they reach a model's output limit.
- An AI cleanup cut off at the model's token limit now gives you the complete transcript and says so, instead of text that stops mid-sentence.
- Metrics: time saved is now based on 40 words per minute of typing, and the page says so.

## [1.87.382] - 2026-09-15

- First public release: the signed installer at voicewink.app, with the free 7-day trial on first run.

## [1.86.381] - 2026-09-14

- About → Support: a "Suggest an improvement" button opens a pre-addressed email.
- Report a problem: the email ends with the VoiceWink version.
- About: a "Third-party licenses" link opens the bundled licence notices.

## [1.85.380] - 2026-09-13

- A model name typed into the AI Enhancement model box no longer appears in VoiceWink's own log lines unless it looks like a model id; provider error responses and the opt-in full prompt log are unchanged.
- Word Replacements: a rule switched off dims immediately instead of after leaving the page.
- Problem reports that include logs now carry a redacted prompt summary (text replaced by its length); the full prompt log stays opt-in.
- The setup wizard's "Help improve VoiceWink" choice now also switches the full prompt log on or off; image prompts stay a separate opt-in in Settings → Diagnostics.
- Word Replacements: the edit row keeps its buttons on the card and the list shows the whole original before trimming.
- Word replacements can be edited in place: the pencil on a row loads it into the boxes above, then Save or Cancel.
- App Modes keep the enhancement you chose for them; it no longer resets to the default when VoiceWink starts.
- The Dictionary page's two descriptions are shorter.
- The Cerebras model list no longer offers gemma-4-31b, which Cerebras stopped serving.
- Filler-word removal no longer deletes real words from Dutch, German and French dictation ("er", "eh", "ah"), and is skipped entirely when a non-English language is selected.
- History is no longer deleted automatically after 7 days by default; the auto-delete option is still available in Settings.
- "Reset all settings" now says what it keeps, and restores Right Ctrl (not Right Alt) as the recording hotkey on keyboards that use AltGr.
- The setup wizard's summary now lists minimize-to-tray, crash reports and the update choices, and says when AI enhancement is on without an API key or model.
- The setup wizard's hotkey step explains Instant recording, and "Send Enter after paste" now says that it sends the message in chat apps.
- Rerunning the setup wizard now updates the AI Enhancement switch on its page.
- "Verbose debug logging" in the Log Viewer now writes debug-level detail to the log, and covers startup too.
- The log opens each session with the app version, Windows version, architecture and the main settings, and problem reports include the same summary.
- Deleting all history no longer deletes the log files.
- The crash-report choice takes effect immediately, in the setup wizard and in Settings.

## [1.84.379] - 2026-09-13

- The Dictionary starts with VoiceWink's own names — the product, the providers, the local models — and three spelling fixes ("voice wing" → VoiceWink, "DeepGram" → Deepgram, "parkit" → Parakeet); remove any you don't need and they stay removed.
- The AI-enhancement model list no longer offers OpenAI's gpt-live-1, a voice-session model that cannot enhance text.
- OpenAI's gpt-image-2.5 Flare and Sunburst now offer the 1K/2K/4K sizes and the 2:1, 1:2 and 9:21 ratios, like gpt-image-2.
- Image options now use each provider's own names: quality reads Low / Medium / High / XHigh / Max (XHigh and Max are new, gpt-image-2.5 only; the old Maximum tier is now High and still sends the same value) and the smallest size reads 512 instead of 0.5K.

## [1.84.378] - 2026-09-13

- Public releases now have a page on GitHub with these notes and the signed installer to download.
- Home shows how long your free trial has left; the last three days turn amber.
- After the free trial ends, the first blocked recording opens the License page for you, and clicking the recorder pill opens it.
- AI enhancement asks reasoning models to answer directly instead of thinking at length, which ends the occasional "No answer: token limit" on Cerebras.
- The re-enhance dialog suggests Qwen 3.8 for Cerebras; Gemma 4 no longer works there, so pick another model if you had it selected.

## [1.83.377] - 2026-09-11

- Send Enter after paste is on by default; switch it off in Settings if you want the caret to stay on the line.
- The License page now names this device, so support can free the right seat when a device dies.

## [1.82.375] - 2026-09-11

- Your license key is re-checked online once after this update, before recording continues.
- Send Enter after paste is now off by default; switch it on in Settings if you use it for chat apps.

## [1.80.373] - 2026-09-09

- Clearer message when an AI model stops before answering.
- License page: the key box shows your stored key (masked) instead of a sentence above it.

## [1.79.372] - 2026-09-09

- Light theme: amber warning and advisory text across the app is now readable (it was too faint).
- License page: when a license has been disabled, the page shows which (masked) key it was.

## [1.78.371] - 2026-09-08

- Privacy Policy: the third-parties section no longer reads as if license checks only happen with cloud features (you will be asked to accept it once).
- Restoring the window no longer adds a second taskbar icon beside the pinned one (if you still see two, unpin and pin it again).
- License page: the check button is a refresh icon beside the status, and the result shows on that line without moving the card.
- A disabled license's status chip reads DISABLED.
- Setup wizard: shorter free-trial text; License page: Start free trial sits between Activate and Buy, and the trial length is stated once.

## [1.78.370] - 2026-09-07

- The license is also re-checked with the server about once a day while VoiceWink stays open.
- The free trial is 7 days, and deleting the app's data no longer restarts it.
- Activating a key does not end the free trial; deactivating returns to the days that were left.
- After a check, the License page says what the license is now.
- "Check now" is the first button on every License panel, and button rows wrap instead of clipping in a narrow window.
- Starting the free trial in the setup wizard takes one click after a failed key entry.
- A recording blocked after the trial says the trial has ended.

## [1.77.369] - 2026-09-06

- The license is re-checked with the server on every start after setup is complete.
- The free trial no longer needs a key or an email.

## [1.76.368] - 2026-09-05

- A license key disabled in the Lemon Squeezy dashboard is now recognised on the next check instead of staying active.
- The License page no longer carries a refused activation's warning onto the tryout card, and a failed check now reads in red.
- The License page's key form is one row of buttons, with the free-trial-key hint always shown.
- License warnings and the status chip are readable in the light theme.

## [1.75.367] - 2026-09-05

- On a PC with two graphics cards, local models now use the dedicated one instead of whichever Windows lists first.
- The GPU acceleration row names the graphics card the selected model is running on.

## [1.74.366] - 2026-09-04

- "Check now" on the License page now tells you what happened, including when it couldn't reach the license server.
- The License page keeps itself up to date instead of showing a state the app has already moved on from.
- Trying VoiceWink without a key is no longer offered on a machine that is already doing so, and that screen now has a way back.
- An expired license key says when it expired, and the status badge agrees with it.
- Several License page messages no longer give a reason the app cannot actually know — being offline, needing to reconnect, or why a key was refused.
- Smaller License page fixes: the disabled-key screen can look up a lost key, the device count no longer reads zero on the machine you just activated, and every Buy button shows where it goes.

## [1.73.365] - 2026-09-04

- Local models switch to the processor when the GPU check finds your graphics card too slow.
- The GPU acceleration row confirms when the selected model is running on your graphics card.
- Whisper no longer transcribes on a graphics card that failed its check; the recording is kept so you can retry on another model.
- The GPU acceleration warning now shows only when it affects the model you have selected.
- The GPU acceleration row says when your graphics card is being checked, and clears its warning the moment you switch it off.

## [1.72.364] - 2026-09-04

- The GPU acceleration switch moved from Settings to the Models page, above the local models it speeds up.
- Setup wizard: the license step keeps its layout when you go back, leads with trying VoiceWink without a key, and shows a Buy button; an expired trial key now leads with Buy on the License page.
- Flipping GPU acceleration now offers to restart VoiceWink so the change applies right away; a restart is refused while a recording or transcription is running.
- If you have crash reporting switched on, a failed graphics-card check now reports your graphics adapters and their driver versions, so a faulty driver can be identified and worked around.

## [1.71.363] - 2026-09-03

- GPU acceleration is checked with a short test clip at start-up; a graphics driver that produces no text is bypassed and local models run on the processor instead.
- A local model that returns no text on the graphics card is retried on the processor, which VoiceWink then keeps using until GPU acceleration is switched off and on again.
- A short recording that captured only silence is treated as no speech instead of restarting the microphone stream; only repeated silent recordings still trigger the restart.
- After a graphics driver update, GPU acceleration is tested again at the next start on its own, instead of waiting for the next VoiceWink update.

## [1.70.362] - 2026-09-03

- Report a problem: if your email app rejects the report, you can now try again before attaching the file yourself
- The log now records which GPU each local speech model is running on
- The GPU acceleration setting shows off and greyed out, with the reason, on a PC that has no GPU driver VoiceWink can use
- Settings now says when local Whisper models are running on the CPU because GPU support could not start on this PC

## [1.69.361] - 2026-09-02

- Models page: local models now show GPU speed stars when GPU acceleration is active, CPU speed stars otherwise
- Setup wizard: the license step now separates the free 7-day trial key from trying without a key, and no longer mentions signing up

## [1.68.360] - 2026-09-02

- Local Whisper models now use your graphics card (GPU) when available — much faster on capable machines, automatic fallback to CPU otherwise
- Parakeet transcription now also uses your graphics card when available — several times faster decoding, automatic fallback to CPU otherwise
- The first dictation after installing no longer pays a one-time GPU preparation delay — it now runs in the background at startup
- New setting: GPU acceleration (on by default, under Settings → General; takes effect at next start)

## [1.67.359] - 2026-09-01

- Fixed Parakeet sometimes returning nothing for a very short dictation
- Parakeet transcribes a bit faster on PCs with more than four processor threads
- Whisper Large V3 Turbo now shows the same accuracy rating as Medium
- The larger local Whisper models transcribe noticeably faster
- Fixed local Whisper occasionally repeating a sentence
- Parakeet now shows a five-star speed rating

## [1.66.358] - 2026-08-31

- On keyboards where Right Alt types characters (AltGr), the setup wizard now suggests Right Ctrl as the recording hotkey
- Hotkey menus and warnings now use friendly key names like "Right Alt" and "Ctrl + Space", with Space, letters and digits in their own sections
- Local Whisper models now show a more realistic speed rating on the Models page
- Accuracy ratings on the Models page now come from real measurements - two models changed rating
- Speed ratings for cloud models now come from real measurements - they all rate equally fast
- Steadier recording waveform: the bars no longer go flat in the pauses between words.
- Hotkeys can now be two-key combinations such as Ctrl+Space, so AltGr stays free for typing € and @.

## [1.65.357] - 2026-08-29

- Fixed: a Bluetooth headset could stay muted for calls after dictating

## [1.64.355] - 2026-08-29

- Speech-model downloads now come from VoiceWink’s own server; the privacy policy was updated to match, so you’ll be asked to accept it once
- Fixed: very quiet recordings could come back empty from a cloud transcription provider
- Speaking faintly against loud background noise is less likely to be discarded as “No speech detected”

## [1.63.354] - 2026-08-26

- Quiet dictation is no longer thrown away — speaking softly, or with your microphone turned down, used to come back as “No speech detected”
- The recording waveform now follows your voice at any microphone level: it rests when you are not speaking, moves while you are, and stays small when the level is too low to transcribe
- Fixed: a microphone that stopped delivering sound was reported as “No speech detected”; VoiceWink now says so plainly and recovers on its own
- Fixed: the “selected mic unavailable” warning was hard to read on top of the live waveform

## [1.62.353] - 2026-08-25

- The old Parakeet engine's leftover files are now removed automatically once the new engine has delivered a transcription
- Fixed: sending a problem report could close VoiceWink instead of opening your email
- Fixed: the faster Parakeet engine never started on installed builds — dictation quietly used the older, slower one, and a brand-new install could not transcribe locally at all

## [1.61.352] - 2026-08-24

- Parakeet transcription is sharply more accurate — far fewer dropped words and sentences; the model updates itself in the background (a one-time 940 MB download), and the Models page then offers to remove the old files
- Updated privacy policy wording about local speech-model downloads; you'll be asked to accept it once
## [1.60.351] - 2026-08-23

- The recorder pill now clears after 10 seconds instead of 15; errors still stay until you dismiss them
- Fixed the taskbar icon turning into a blank Windows icon after reopening the window from the system tray
- Corrected the Lemon Squeezy name in the app and legal documents; the updated legal text asks for one re-acceptance
- Fixed dictated text being pasted twice into slow-responding apps

## [1.59.350] - 2026-08-22

- Updated license agreement and privacy policy (now lawyer-reviewed); you'll be asked to accept them once
- Starting an image generation now shows its progress right away instead of waiting behind a retry message
- History keeps your place when a new transcription arrives instead of jumping back to the top
- Report a problem now explains it when your email app can't take the attachment automatically

## [1.58.349] - 2026-08-17

- The prompt trace now shows which language was used and why

## [1.55.345] - 2026-08-17

- Redo now pastes into the text box you dictated into, instead of falling back to the clipboard
- Redo no longer presses Enter, so a corrected message is never sent without you reading it
- The microphone picker in Settings no longer squeezes its description into a narrow column
- Dictation started while a model or retry dialog is open is copied to the clipboard instead of being typed into VoiceWink

## [1.54.344] - 2026-08-15

- Parakeet no longer drops the final word of some dictations

## [1.53.342] - 2026-08-13

- The mini recorder now says "Enhancing…" for the whole enhancement, instead of swapping in a stop-button hint partway through.

## [1.53.341] - 2026-08-10

- The mini recorder now says "Done" when your text or image is pasted.

## [1.53.339] - 2026-08-09

- VoiceWink can now install updates on its own — on by default, and never while you are recording, transcribing, or generating an image.
- Onboarding now asks whether VoiceWink should check for and install updates automatically.

## [1.52.337] - 2026-08-08

- Quiet audio files now get the same volume boost as quiet recordings before transcription.
- Download and Audio Transcribe buttons now turn into Cancel while working, instead of sitting greyed out beside a separate cancel button.
- Onboarding no longer shows the Terms and Privacy step once you have already accepted them.
- Onboarding now offers local transcription first and selects it by default.
- Onboarding's startup step now also offers "Minimize to tray".
- Transcription model names appear in plain language; an unrecognised selection now says so instead of showing a file name.
- Onboarding's download step now explains its recommendation for your chosen language.
- The unsupported-language warning no longer suggests auto-detect will cope, and during onboarding it names the model to download.
- Fixed: starting a recording twice in quick succession could silently record nothing.
- The recorder now warns within seconds if the microphone stops mid-recording.
- Fixed: a recording started right after a slow one could be cut short.

## [1.51.336] - 2026-08-06

- Fixed: long recordings could stop partway through when transcribing with a local Parakeet model.
- Fixed: quiet recordings could transcribe as empty or incomplete with the Parakeet model.
- Fixed the app taking minutes to become responsive when launched right after a Windows restart.

## [1.50.335] - 2026-08-05

- Recording now starts instantly when you press the hotkey. Settings → Audio → "Instant recording" (on by default) keeps the microphone ready; turn it off to release it between recordings.

## [1.43.334] - 2026-08-05

- Local models now say which engine they run — "Parakeet" and "Whisper Tiny/Base/Small/Medium/Large V3 Turbo" — with Parakeet first and the Whisper models largest first.
- Recordings are filtered before being converted, so high-frequency sound no longer folds down into the speech range.
- Settings is reorganised: a General section at the top, Data Management split into History cleanup, Your data and Settings backup, and the prompt, recording and crash-report options moved to a new Diagnostics section — so the Log Viewer shows the log again.
- The image model list opens instantly, plus smaller fixes and polish.

## [1.42.333] - 2026-08-04

- **Parakeet (Fast Multilingual)** — a new local model, roughly 15× faster than the previous default on CPU. New installs now start on it.
- The English-only local models are gone; if you used one you now use its multilingual version. Local model files VoiceWink no longer supports are deleted, freeing the space they used.
- The Models page now tells you when the selected model cannot transcribe your chosen language, instead of silently detecting it.
- AVIF reference images, a fixed crash in the image options dialog, correct clipboard copying for non-PNG images, and smaller display fixes.

## [1.41.332] - 2026-08-03

- **OpenAI GPT Transcribe** — more accurate than GPT-4o Transcribe and cheaper per minute. Your dictionary and trigger words can be sent to it for better recognition.
- Compact versions of the Small, Medium, Large V3 and Large V3 Turbo local models — same models, roughly a third of the download.
- Choose which microphone VoiceWink records from (Settings → Audio); if it is unavailable, the system default is used for that recording.
- Very soft and whispered recordings are boosted automatically so speech recognition can hear them.
- Cleanup prompts are much better: misheard words are corrected, spoken punctuation becomes real marks, numbers and dates are written normally, long dictation comes back in paragraphs, and nothing is filled in with placeholders like "[Name]". The E-mail prompt adds a greeting and closing only when you actually wanted one.
- A dictation that fails while connecting on a weak network now retries once automatically instead of asking you to tap Retry.
- The recorder shows "Starting…" while the microphone opens, and recording begins a little sooner.
- Every cloud provider now has a "Get API key" link, model lists carry short guidance, and the mini recorder's colours match its state — plus smaller fixes and polish.

## [1.34.331] - 2026-07-31

- The recorder now tells you when enhancement could not run because no model or an unsupported model was selected, instead of quietly pasting the raw transcription.
- Fixed a crash after saving an API key or switching AI providers quickly.
- Tidier Gemini, OpenRouter and Cerebras model lists, with Gemma models now offered.

## [1.34.330] - 2026-07-30

- **Paste reliability**: dictated text now lands in Claude and WhatsApp instead of silently going nowhere, VoiceWink checks that the text actually arrived and retries when it did not, and a paste that fails shows a warning instead of reporting success.
- Switching to another text field at the last moment no longer pastes into the wrong one, and an unresponsive app can no longer grab focus seconds after a paste.
- Right-click the mini recorder to hide it while a long job finishes; restore it from the tray.
- The mini recorder is kept out of screenshots and screen recordings by default.
- A rejected license check now stops recording instead of continuing on the last successful check.
- Clearer license wording, refreshed default models, and smaller fixes.

## [1.34.329] - 2026-07-27

- Prompt and output logging is now available in every build (off by default), and problem reports can include prompt logs and kept audio recordings.
- New option to keep audio recordings for 7 days for debugging.
- Clearer provider error messages in the mini recorder.

## [1.33.328] - 2026-07-26

- Set the speech recognition language per AI enhancement — a translation prompt can carry its own source language.
- Mini-recorder messages now say what happened to your text ("Text pasted", "Enhancement timed out — pasted transcription").
- The Models page notices Whisper files deleted from disk instead of pretending they are still installed.
- The delete-history dialog explains exactly what is removed and what is kept.

## [1.33.327] - 2026-07-25

- Transcription errors now name the real cause instead of blaming your connection or your API key.
- Shorter, plainer status messages in the mini recorder.

## [1.33.326] - 2026-07-24

- Smaller fixes: pages no longer jump back to the top when a button refreshes them, the amber Retry pill no longer reappears endlessly, and no-speech detection is hardened against a rare crash.

## [1.33.325] - 2026-07-24

- Near-silent recordings no longer paste hallucinated text ("Thank you.", etc.) — real voice-activity detection screens recordings, and a blocked recording offers Retry instead of being discarded.
- Export and import your settings to a file (Settings → Settings backup), excluding API keys, license and device-specific state.
- The default local transcription model is now Small (was Base) for better accuracy.
- A new Enable Dictionary switch, a choice of whether minimizing hides to the tray, and smaller fixes.
- Updated the bundled SQLite database engine to fix a security vulnerability (CVE-2025-6965).

## [1.33.324] - 2026-07-19

- Deleting an enhancement that an App Mode uses now warns you first and names the affected App Modes.
- Adding a prompt or an App Mode opens its editor immediately instead of appending a blank one to the list.
- Updated builds refresh the built-in prompts and App-Mode presets when they have been improved; your own custom prompts are kept.
- Smaller fixes and polish.

## [1.33.323] - 2026-07-18

- Prompt trigger words are recognised far more reliably, including when the transcription adds punctuation ("Hey, assistant.").
- Many more Dictionary words now reach the recognizer in each dictation.
- New application icon, plus smaller fixes.

## [1.32.322] - 2026-07-18

- Dictionary words now improve Deepgram transcription automatically, and ElevenLabs transcription via an opt-in toggle (ElevenLabs bills keyterms at +20%).
- "No speech detected" now keeps the recording and offers Retry — switch the transcription model and try again instead of losing the dictation.
- Dictations keep their language through enhancement unless the prompt itself translates, and cleanup prompts no longer answer questions you dictate.
- Improved built-in prompt templates, and ElevenLabs Scribe v1 selections now use Scribe v2.

## [1.31.321] - 2026-07-17

- AI enhancement no longer pastes a reasoning model's internal thought process.
- Push-to-talk no longer stops working after a recording is stopped from the pill, tray, or main window.

## [1.31.320] - 2026-07-17

- Various improvements and bug fixes.

## [1.23.284] - 2026-06-13

- Export my data, Delete transcription history, and Delete all my data (Settings → Data Management).
- In-app About card and a "What's new" dialog after updates.

## [1.23.283] - 2026-06-12

- Starting a free trial no longer leaves the License page stuck on the key-entry form.

## [1.23.281] - 2026-06-03

- VoiceWink checks for updates after launch and daily, with a dot on the Updates sidebar entry.

## [1.23.280] - 2026-05-30

- Internal release-pipeline, installer, and packaging improvements.
