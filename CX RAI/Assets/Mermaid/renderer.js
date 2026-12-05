(function () {
    'use strict';
    var serial = 0;
    function notify(value) {
        window.cxRenderResult = value;
    }
    window.takeDiagramResult = function () {
        if (!window.cxRenderResult) return '';
        var text = JSON.stringify(window.cxRenderResult);
        window.cxRenderResult = null;
        return text;
    };
    window.renderDiagram = function (source, theme) {
        var version = ++serial;
        var host = document.getElementById('diagram');
        host.textContent = '';
        if (typeof source !== 'string' || source.length > 60000 ||
            /%%\s*\{|^\s*---|^\s*(click|link|links)\s/im.test(source)) {
            notify({ ok: false, error: 'unsupported_directive' });
            return;
        }
        var dark = theme === 'dark';
        window.cxMermaid.initialize({
            startOnLoad: false, securityLevel: 'strict', suppressErrorRendering: true,
            theme: 'base', maxTextSize: 60000, maxEdges: 300,
            themeVariables: {
                darkMode: dark, background: 'transparent', useGradient: false,
                primaryColor: dark ? '#263f5c' : '#e5efff', primaryTextColor: dark ? '#f2f6fc' : '#192d46',
                primaryBorderColor: dark ? '#8AB4F8' : '#4285F4', nodeBorder: dark ? '#8AB4F8' : '#4285F4',
                secondaryColor: dark ? '#244b48' : '#dff4ed', tertiaryColor: dark ? '#4d435d' : '#f0e8fa',
                lineColor: dark ? '#c2cddd' : '#52657c', textColor: dark ? '#f2f6fc' : '#192d46',
                mainBkg: dark ? '#263f5c' : '#e5efff', clusterBkg: dark ? '#263645' : '#edf3fa',
                nodeTextColor: dark ? '#f2f6fc' : '#192d46', edgeLabelBackground: 'transparent',
                pie1: '#588ed4', pie2: '#58af9b', pie3: '#d8a252', pie4: '#a58bc8',
                pie5: '#d08087', pie6: '#72adbd', pieStrokeColor: dark ? '#d5dfed' : '#52657c',
                pieSectionTextColor: '#15283d', pieLegendTextColor: dark ? '#f2f6fc' : '#192d46',
                pieTitleTextColor: dark ? '#f2f6fc' : '#192d46'
            },
            deterministicIds: true, htmlLabels: false, fontFamily: 'Segoe UI, sans-serif',
            flowchart: { htmlLabels: false, useMaxWidth: false },
            sequence: { useMaxWidth: false },
            secure: ['securityLevel', 'startOnLoad', 'maxTextSize', 'maxEdges', 'htmlLabels', 'flowchart']
        });
        Promise.resolve().then(function () {
            return window.cxMermaid.render('cxDiagram' + version, source, host);
        }).then(function (result) {
            if (version !== serial) return;
            var doc = new DOMParser().parseFromString(result.svg, 'image/svg+xml');
            var svg = doc.documentElement;
            var forbidden = svg.querySelectorAll('script,foreignObject,image,a,iframe,object,filter');
            for (var i = 0; i < forbidden.length; i++) forbidden[i].parentNode.removeChild(forbidden[i]);
            var all = svg.querySelectorAll('*');
            for (var n = 0; n < all.length; n++) {
                // EdgeHTML cannot rasterize Mermaid's SVG shadow filters reliably.
                if (all[n].tagName.toLowerCase() === 'style')
                    all[n].textContent = all[n].textContent.replace(/\bfilter\s*:[^;}]+;?/gi, 'filter:none;');
                var attributes = Array.prototype.slice.call(all[n].attributes);
                for (var a = 0; a < attributes.length; a++) {
                    var attribute = attributes[a];
                    if (/^on/i.test(attribute.name) || /href$/i.test(attribute.name) || attribute.name === 'filter') all[n].removeAttribute(attribute.name);
                    else if (attribute.name === 'style')
                        all[n].setAttribute('style', attribute.value.replace(/\bfilter\s*:[^;}]+;?/gi, 'filter:none;'));
                }
            }
            // Measure the complete SVG before rasterizing: pie legends and long labels
            // can extend past Mermaid's declared viewBox, especially in EdgeHTML.
            host.textContent = '';
            host.appendChild(document.importNode(svg, true));
            var measured = host.querySelector('svg');
            var viewBox = (svg.getAttribute('viewBox') || '0 0 800 400').split(/[ ,]+/).map(Number);
            if (viewBox.length !== 4 || !viewBox.every(isFinite) || viewBox[2] <= 0 || viewBox[3] <= 0)
                throw new Error('invalid_bounds');
            var left = viewBox[0], top = viewBox[1], right = left + viewBox[2], bottom = top + viewBox[3];
            var bounds = measured.getBBox();
            if (bounds.width > 0 && bounds.height > 0) {
                left = Math.min(left, bounds.x - 8); top = Math.min(top, bounds.y - 8);
                right = Math.max(right, bounds.x + bounds.width + 8); bottom = Math.max(bottom, bounds.y + bounds.height + 8);
            }
            var width = right - left, height = bottom - top;
            svg.setAttribute('viewBox', [left, top, width, height].join(' '));
            svg.setAttribute('preserveAspectRatio', 'xMidYMid meet');
            svg.style.maxWidth = 'none';
            svg.style.background = 'transparent';
            // Bound the bitmap, not the SVG dimensions, so long/tall diagrams keep
            // their aspect ratio and all content at every display scale.
            var scale = Math.min(2, 2400 / Math.max(width, height));
            svg.setAttribute('width', String(width)); svg.setAttribute('height', String(height));
            var image = new Image();
            image.onload = function () {
                if (version !== serial) return;
                try {
                    var canvas = document.createElement('canvas');
                    canvas.width = Math.ceil(width * scale); canvas.height = Math.ceil(height * scale);
                    var context = canvas.getContext('2d');
                    context.clearRect(0, 0, canvas.width, canvas.height);
                    context.drawImage(image, 0, 0, canvas.width, canvas.height);
                    notify({ ok: true, png: canvas.toDataURL('image/png'), width: width, height: height });
                    host.textContent = '';
                } catch (error) { notify({ ok: false, error: 'raster_failed' }); }
            };
            image.onerror = function () { notify({ ok: false, error: 'svg_failed' }); };
            image.src = 'data:image/svg+xml;charset=utf-8,' + encodeURIComponent(new XMLSerializer().serializeToString(svg));
        }).catch(function (error) {
            window.cxRenderFailure = String(error && (error.stack || error.message) || error);
            notify({ ok: false, error: 'invalid_diagram' });
        });
    };
}());
