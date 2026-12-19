require.config({ paths: { vs: './vs' } });
require(['vs/editor/editor.main'], function () {
  const editor = monaco.editor.create(document.getElementById('editor'), { value: '', language: 'plaintext', readOnly: true, domReadOnly: true, automaticLayout: true, minimap: { enabled: false }, scrollBeyondLastLine: false });
  window.chrome.webview.addEventListener('message', function (event) {
    if (event.data?.type !== 'setText') return;
    editor.setValue(event.data.text);
    monaco.editor.setModelLanguage(editor.getModel(), event.data.language || 'plaintext');
    monaco.editor.setTheme(event.data.dark ? 'vs-dark' : 'vs');
  });
  window.addEventListener('pagehide', () => editor.dispose(), { once: true });
  window.chrome.webview.postMessage({ type: 'ready' });
});
