(function () {
    'use strict';
    if (!Node.prototype.getRootNode) {
        Node.prototype.getRootNode = function () {
            var current = this;
            while (current.parentNode) current = current.parentNode;
            return current;
        };
    }
    try { new window.CSSStyleSheet(); }
    catch (unsupported) {
        // EdgeHTML has stylesheet objects, but cannot construct them directly.
        window.CSSStyleSheet = function () {
            var style = document.createElement('style');
            document.head.appendChild(style);
            return style.sheet;
        };
    }
}());
