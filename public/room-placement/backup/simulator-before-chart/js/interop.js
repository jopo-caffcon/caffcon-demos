// Small browser helpers called from C#. Clipboard needs a click; downloads may be blocked inside a sandboxed viewer.
window.roomsim = {
  copy: async function (text) {
    try { await navigator.clipboard.writeText(text); return true; } catch (e) { return false; }
  },
  download: function (name, text, mime) {
    try {
      const blob = new Blob([text], { type: mime || 'text/plain' });
      const a = document.createElement('a');
      a.href = URL.createObjectURL(blob); a.download = name;
      document.body.appendChild(a); a.click(); a.remove();
      setTimeout(() => URL.revokeObjectURL(a.href), 2000);
      return true;
    } catch (e) { return false; }
  }
};
