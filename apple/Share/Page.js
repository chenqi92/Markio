var ExtensionPreprocessingJS = {
    run: function(arguments) {
        var selectionHtml = "";
        try {
            var sel = window.getSelection ? window.getSelection() : null;
            if (sel && sel.rangeCount > 0) {
                var box = document.createElement("div");
                for (var i = 0; i < sel.rangeCount; i++) {
                    box.appendChild(sel.getRangeAt(i).cloneContents());
                }
                selectionHtml = box.innerHTML || String(sel.toString() || "");
            }
        } catch (_) {}
        arguments.completionFunction({
            url: String(window.location ? window.location.href : ""),
            base: String(document.baseURI || (window.location ? window.location.href : "")),
            title: String(document.title || ""),
            html: document.documentElement ? String(document.documentElement.outerHTML || "") : "",
            selection: String(selectionHtml || "")
        });
    },
    finalize: function(arguments) {}
};
