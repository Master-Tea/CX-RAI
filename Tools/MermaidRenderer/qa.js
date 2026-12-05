document.getElementById('run').onclick = async function () {
    const button = this;
    button.disabled = true;
    const results = document.getElementById('results');
    const frame = document.getElementById('renderer').contentWindow;
    const cases = await (await fetch('cases.json')).json();
    const rows = [];
    for (const theme of ['light', 'dark']) {
        for (const test of cases) {
            frame.cxRenderResult = null;
            frame.renderDiagram(test.code, theme);
            const start = performance.now();
            while (!frame.cxRenderResult && performance.now() - start < 20000) await new Promise(resolve => setTimeout(resolve, 20));
            const result = frame.cxRenderResult;
            let pass = !!result && (test.reject ? !result.ok : result.ok && result.png.startsWith('data:image/png;base64,') && result.png.length > 100);
            let transparentPixels = 0;
            if (pass && result.ok) {
                const image = new Image();
                image.src = result.png;
                await image.decode();
                const canvas = document.createElement('canvas');
                canvas.width = image.naturalWidth; canvas.height = image.naturalHeight;
                const context = canvas.getContext('2d');
                context.drawImage(image, 0, 0);
                const pixels = context.getImageData(0, 0, canvas.width, canvas.height).data;
                for (let alpha = 3; alpha < pixels.length; alpha += 4) if (!pixels[alpha]) transparentPixels++;
                const ratio = result.width / result.height;
                pass = transparentPixels > 0 && Math.max(canvas.width, canvas.height) <= 2400 &&
                    Math.abs(canvas.width / canvas.height - ratio) / ratio < .03;
            }
            rows.push({ name: test.name, theme, pass, transparentPixels, width: result?.width, height: result?.height, error: result?.error });
            if (result?.ok && test.name === 'flowchart') document.getElementById('preview').src = result.png;
            results.textContent = rows.map(row => `${row.pass ? 'PASS' : 'FAIL'} ${row.theme} ${row.name}${row.error ? ' (' + row.error + ')' : ''}`).join('\n');
        }
    }
    results.textContent += `\nRESULT ${rows.filter(row => row.pass).length}/${rows.length}`;
    document.body.dataset.complete = 'true';
    document.body.dataset.passed = String(rows.every(row => row.pass));
    window.qaResults = rows;
    button.disabled = false;
};
