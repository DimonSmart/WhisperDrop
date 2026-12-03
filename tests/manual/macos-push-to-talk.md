# macOS Push-to-Talk acceptance checks

Run on a clean macOS Apple Silicon account with ParakeetDrop and a downloaded Parakeet Ultra Q8_0 model.

1. Launch ParakeetDrop and confirm the menu-bar status item offers Open, Enable/Disable Dictation, and Exit. Exit must close the process and remove temporary recording files.
2. Enable dictation. Grant microphone access when prompted. Grant Accessibility and Input Monitoring access in System Settings when requested, then enable dictation again. Confirm denied permissions leave capture unavailable and show actionable guidance.
3. Focus an ordinary text field in another application, hold Ctrl+Shift+Space, speak, and release. Confirm the recording indicator appears only while microphone capture is active, stays above other windows without taking focus, and disappears as soon as capture stops.
4. Confirm release creates one Push-to-Talk item in the shared queue and starts local recognition. Confirm recognized Unicode text is submitted once to the original field and the status is Submitted rather than Inserted.
5. Switch to another application or field while recording or before recognition completes. Confirm no text is inserted into the new target and the transcript remains available in history.
6. Try a password field, a shortcut already in use, missing microphone permission, and an unavailable model. Confirm insertion is skipped or capture is rejected as applicable and audio remains recoverable after recognition failure.
7. Verify a short tap does not create an empty queue item, repeated key-down does not start a second recording, releasing a required modifier stops capture, locking the screen or putting the Mac to sleep stops capture, and rapid recordings remain sequential queue items.
8. Disable dictation from the menu-bar item and Settings. Confirm the shortcut stops recording, while ordinary microphone recording and file transcription continue to work.
