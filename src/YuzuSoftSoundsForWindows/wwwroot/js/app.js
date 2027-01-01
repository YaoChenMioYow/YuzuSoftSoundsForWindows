// 少量辅助脚本：窗口标题同步、滚动与键盘焦点
window.yuzu = {
  scrollToTop(selector) {
    const el = document.querySelector(selector);
    if (el) el.scrollTop = 0;
  },
  scrollToBottom(selector) {
    const el = document.querySelector(selector);
    if (el) el.scrollTop = el.scrollHeight;
  },
  focusFirst(selector) {
    const el = document.querySelector(selector);
    if (el) {
      const focusable = el.querySelector("input, button, fluent-button, fluent-text-field, fluent-select") || el;
      if (focusable && typeof focusable.focus === "function") focusable.focus();
    }
  },
};
