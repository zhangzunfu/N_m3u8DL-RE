(() => {
    'use strict';

    const token = document.querySelector('meta[name="re-token"]').content;
    const $ = (selector) => document.querySelector(selector);

    const state = {
        lang: localStorage.getItem('re-lang') || detectLang(),
        info: null,
        probe: null,
        jobState: 'idle',
        selected: new Set(),
        es: null,
        tasks: new Map(),
        saveDir: '',
        busy: false,
    };

    function detectLang() {
        const nav = navigator.language || 'zh-CN';
        if (nav.toLowerCase().startsWith('zh')) {
            return /tw|hk|mo/i.test(nav) ? 'zh-TW' : 'zh-CN';
        }
        return 'en-US';
    }

    function t(key, vars) {
        const dict = I18N[state.lang] || I18N['zh-CN'];
        let text = dict[key] ?? I18N['en-US'][key] ?? key;
        if (vars) {
            for (const [name, value] of Object.entries(vars)) {
                text = text.split('{' + name + '}').join(value);
            }
        }
        return text;
    }

    function applyI18n() {
        document.documentElement.lang = state.lang;
        document.querySelectorAll('[data-i18n]').forEach((el) => {
            el.textContent = t(el.dataset.i18n);
        });
        $('#lang').value = state.lang;
        renderJobState();
        renderTrackKinds();
        renderSelectionInfo();
        renderTasks();
    }

    async function api(path, body) {
        const init = {
            method: body === undefined ? 'GET' : 'POST',
            headers: { 'X-RE-Token': token },
        };
        if (body !== undefined) {
            init.headers['Content-Type'] = 'application/json';
            init.body = JSON.stringify(body);
        }

        const response = await fetch(path, init);
        const text = await response.text();
        let data = null;
        if (text) {
            try { data = JSON.parse(text); } catch { data = null; }
        }
        if (!response.ok) {
            const message = (data && (data.message || data.error)) || response.statusText;
            throw new Error(message);
        }
        return data;
    }

    let toastTimer = null;
    function toast(message) {
        const el = $('#toast');
        el.textContent = message;
        el.classList.add('show');
        clearTimeout(toastTimer);
        toastTimer = setTimeout(() => el.classList.remove('show'), 2600);
    }

    function setBanner(kind, message) {
        const el = $('#banner');
        if (!kind) {
            el.className = 'banner';
            el.textContent = '';
            return;
        }
        el.className = 'banner show ' + kind;
        el.textContent = message;
    }

    function setBusy(busy) {
        state.busy = busy;
        $('#btn-probe').disabled = busy;
        $('#btn-start').disabled = busy;
    }

    function formatDuration(seconds) {
        if (!seconds || seconds <= 0) return '-';
        const total = Math.round(seconds);
        const h = Math.floor(total / 3600);
        const m = Math.floor((total % 3600) / 60);
        const s = total % 60;
        const pad = (n) => String(n).padStart(2, '0');
        return h > 0 ? `${h}:${pad(m)}:${pad(s)}` : `${pad(m)}:${pad(s)}`;
    }

    function formatBytes(bytes) {
        const value = Number(bytes) || 0;
        if (value <= 0) return '-';
        const units = ['B', 'KB', 'MB', 'GB', 'TB'];
        let index = 0;
        let size = value;
        while (size >= 1024 && index < units.length - 1) {
            size /= 1024;
            index++;
        }
        return size.toFixed(2) + units[index];
    }

    function formatBandwidth(value) {
        if (!value) return '-';
        return Math.round(value / 1000) + ' ' + t('unit.kbps');
    }

    /* ---------------- 轨道列表 ---------------- */

    function renderTracks() {
        const body = $('#track-body');
        body.innerHTML = '';
        if (!state.probe) return;

        for (const track of state.probe.tracks) {
            const tr = document.createElement('tr');
            tr.dataset.id = track.id;

            const tdCheck = document.createElement('td');
            const checkbox = document.createElement('input');
            checkbox.type = 'checkbox';
            checkbox.checked = state.selected.has(track.id);
            checkbox.addEventListener('change', () => {
                toggleTrack(track.id, checkbox.checked);
            });
            tdCheck.appendChild(checkbox);

            const tdKind = document.createElement('td');
            const kind = document.createElement('span');
            kind.className = 'kind ' + track.kind;
            kind.textContent = t('kind.' + track.kind);
            tdKind.appendChild(kind);

            const cells = [
                track.codecs || '-',
                track.resolution || '-',
                track.language || (track.groupId || '-'),
                formatBandwidth(track.bandwidth),
                String(track.segmentsCount ?? '-'),
                formatDuration(track.totalDuration),
            ].map((text) => {
                const td = document.createElement('td');
                td.textContent = text;
                return td;
            });

            tr.append(tdCheck, tdKind, ...cells);
            // 整行可点击切换勾选，命中复选框时交给复选框自身处理
            tr.addEventListener('click', (event) => {
                if (event.target === checkbox) return;
                checkbox.checked = !checkbox.checked;
                toggleTrack(track.id, checkbox.checked);
            });
            body.appendChild(tr);
        }

        $('#track-count').textContent = String(state.probe.tracks.length);
        const mode = state.probe.isLive ? t('track.live') : t('track.vod');
        $('#probe-info').textContent = summaryText();
        renderSelectionInfo();
        $('#card-tracks').classList.remove('hidden');
    }

    function toggleTrack(id, checked) {
        if (checked) state.selected.add(id);
        else state.selected.delete(id);
        renderSelectionInfo();
    }

    /* 轨道数量与已选数量提示，便于快速判断当前选择 */
    function renderSelectionInfo() {
        if (!state.probe) return;
        const tracks = state.probe.tracks;
        const countOf = (kind) => tracks.filter((x) => x.kind === kind).length;
        $('#selected-count').textContent = t('track.selected', { n: state.selected.size });

        const parts = [];
        for (const kind of ['video', 'audio', 'subtitle']) {
            const count = countOf(kind);
            if (count > 0) parts.push(t('kind.' + kind) + ' ' + count);
        }
        $('#kind-summary').textContent = parts.length ? '· ' + parts.join(' · ') : '';
    }

    function renderTrackKinds() {
        if (!state.probe) return;
        document.querySelectorAll('#track-body .kind').forEach((el, index) => {
            const track = state.probe.tracks[index];
            if (track) el.textContent = t('kind.' + track.kind);
        });
        $('#probe-info').textContent = summaryText();
    }

    function summaryText() {
        if (!state.probe) return '';
        const mode = state.probe.isLive ? t('track.live') : t('track.vod');
        return t('track.summary', {
            url: state.probe.url,
            name: state.probe.saveName,
            tmp: state.probe.tmpDir,
        }) + ' · ' + mode;
    }

    function defaultSelection(tracks) {
        const selected = new Set();
        const firstVideo = tracks.find((x) => x.kind === 'video');
        if (firstVideo) selected.add(firstVideo.id);
        const firstAudio = tracks.find((x) => x.kind === 'audio');
        if (firstAudio) selected.add(firstAudio.id);
        return selected;
    }

    /* ---------------- 进度 ---------------- */

    function renderProgress(payload) {
        const container = $('#tasks');
        if (!payload || !payload.tasks) return;

        const alive = new Set();
        for (const task of payload.tasks) {
            alive.add(task.id);
            state.tasks.set(task.id, task);
            let row = container.querySelector(`[data-task="${task.id}"]`);
            if (!row) {
                row = document.createElement('div');
                row.className = 'task';
                row.dataset.task = String(task.id);
                row.innerHTML = '<span class="name"></span><span class="bar"><i></i></span>'
                    + '<span class="num pct"></span><span class="num seg"></span>'
                    + '<span class="num size"></span><span class="num speed"></span>'
                    + '<span class="state-chip"></span>';
                container.appendChild(row);
            }
            const percent = Math.max(0, Math.min(100, Number(task.percentage) || 0));
            row.querySelector('.name').textContent = task.description || ('#' + task.id);
            row.querySelector('.bar > i').style.width = percent.toFixed(1) + '%';
            row.querySelector('.bar').classList.toggle('done', !!task.isFinished);
            row.querySelector('.pct').textContent = percent.toFixed(1) + '%';
            const value = Number(task.value) || 0;
            const maxValue = Number(task.maxValue) || 0;
            row.querySelector('.seg').textContent = maxValue > 0
                ? Math.round(value) + '/' + Math.round(maxValue)
                : '-';
            const chip = row.querySelector('.state-chip');
            chip.textContent = t(task.isFinished ? 'task.done' : 'task.running');
            chip.className = 'state-chip ' + (task.isFinished ? 'done' : 'running');
            // 首个分片完成前后端只给出已下载字节数，这里做一次兜底展示
            const sizeText = task.sizeText && task.sizeText !== '-'
                ? task.sizeText
                : formatBytes(task.downloadedBytes);
            const speedText = task.speedText && task.speedText !== '-'
                ? task.speedText
                : (task.speedBytes > 0 ? formatBytes(task.speedBytes) + '/s' : '-');
            row.querySelector('.size').textContent = sizeText || '-';
            row.querySelector('.speed').textContent = speedText || '-';
        }

        container.querySelectorAll('[data-task]').forEach((row) => {
            if (!alive.has(Number(row.dataset.task))) row.remove();
        });

        updateSummary(payload.tasks);
    }

    /* 汇总条：由各任务的分片数与字节数聚合，不额外请求接口 */
    function updateSummary(tasks) {
        let value = 0;
        let maxValue = 0;
        let speed = 0;
        let size = 0;
        for (const task of tasks) {
            value += Number(task.value) || 0;
            maxValue += Number(task.maxValue) || 0;
            speed += Number(task.speedBytes) || 0;
            size += Number(task.downloadedBytes) || 0;
        }

        $('#sum-percent').textContent = maxValue > 0
            ? (Math.min(100, value / maxValue * 100)).toFixed(1) + '%'
            : '-';
        $('#sum-segments').textContent = maxValue > 0
            ? Math.round(value) + '/' + Math.round(maxValue)
            : '-';
        $('#sum-size').textContent = size > 0 ? formatBytes(size) : '-';
        $('#sum-speed').textContent = speed > 0 ? formatBytes(speed) + '/s' : '-';
    }

    function renderTasks() {
        if (state.tasks.size === 0) return;
        renderProgress({ tasks: Array.from(state.tasks.values()) });
    }

    function resetTasks() {
        state.tasks.clear();
        $('#tasks').innerHTML = '';
        updateSummary([]);
    }

    /* ---------------- 日志 ---------------- */

    const MAX_LOG_LINES = 2000;
    const logStats = { total: 0, info: 0, warn: 0, error: 0, debug: 0 };

    function refreshLogStats() {
        $('#cnt-info').textContent = String(logStats.info);
        $('#cnt-warn').textContent = String(logStats.warn);
        $('#cnt-error').textContent = String(logStats.error);
        $('#log-count').textContent = String(logStats.total);
    }

    function resetLogStats() {
        logStats.total = 0;
        logStats.info = 0;
        logStats.warn = 0;
        logStats.error = 0;
        logStats.debug = 0;
        refreshLogStats();
    }

    function appendLog(entry) {
        const box = $('#log');
        const line = document.createElement('div');
        line.className = 'line';
        line.dataset.level = entry.level;

        const time = document.createElement('span');
        time.className = 'time';
        time.textContent = entry.time;

        const level = document.createElement('span');
        level.className = 'lv ' + entry.level;
        level.textContent = entry.level.toUpperCase();

        const message = document.createElement('span');
        message.className = 'msg';
        message.textContent = entry.message;

        line.append(time, level, message);
        box.appendChild(line);

        logStats.total += 1;
        if (entry.level in logStats) logStats[entry.level] += 1;
        refreshLogStats();

        while (box.childElementCount > MAX_LOG_LINES) {
            box.removeChild(box.firstElementChild);
        }

        if ($('#log-autoscroll').checked) {
            box.scrollTop = box.scrollHeight;
        }
    }

    /* ---------------- 状态机 ---------------- */

    function renderJobState() {
        const label = t('state.' + state.jobState);
        $('#job-state').textContent = label;

        const dot = $('#state-dot');
        dot.className = 'dot';
        if (state.jobState === 'probing' || state.jobState === 'downloading' || state.jobState === 'canceling') dot.classList.add('running');
        else if (state.jobState === 'succeeded') dot.classList.add('ok');
        else if (state.jobState === 'failed') dot.classList.add('error');
        else if (state.jobState === 'canceled') dot.classList.add('warn');

        const text = $('#state-text');
        if (state.jobState === 'probing') text.textContent = t('msg.probing');
        else if (state.jobState === 'selection') text.textContent = state.probe ? t('msg.probeDone', { count: state.probe.tracks.length }) : '';
        else if (state.jobState === 'downloading') text.textContent = t('msg.starting');
        else if (state.jobState === 'succeeded') text.textContent = t('msg.done');
        else if (state.jobState === 'canceled') text.textContent = t('msg.canceled');
        else if (state.jobState === 'failed') text.textContent = '';
        else text.textContent = '';

        const running = state.jobState === 'downloading' || state.jobState === 'canceling';
        $('#btn-cancel').disabled = !running;
        $('#card-progress').classList.toggle('hidden', state.jobState === 'idle' || state.jobState === 'probing' || state.jobState === 'selection');
    }

    function applyState(payload) {
        if (!payload || !payload.state) return;
        const previous = state.jobState;
        state.jobState = payload.state;

        if (payload.state === 'probing') {
            setBusy(true);
            setBanner(null);
        } else if (payload.state === 'selection') {
            setBusy(false);
        } else if (payload.state === 'downloading') {
            setBusy(true);
            setBanner(null);
            if (previous !== 'downloading') resetTasks();
        } else if (payload.state === 'succeeded') {
            setBusy(false);
            setBanner('ok', t('msg.done'));
        } else if (payload.state === 'failed') {
            setBusy(false);
            setBanner('error', t('msg.failed', { msg: payload.message || '' }));
        } else if (payload.state === 'canceled') {
            setBusy(false);
            setBanner('warn', t('msg.canceled'));
        }

        renderJobState();
    }

    function connectEvents() {
        if (state.es) state.es.close();
        const es = new EventSource('/api/events?token=' + encodeURIComponent(token));
        state.es = es;

        es.addEventListener('log', (event) => {
            try { appendLog(JSON.parse(event.data)); } catch { /* ignore */ }
        });
        es.addEventListener('state', (event) => {
            try { applyState(JSON.parse(event.data)); } catch { /* ignore */ }
        });
        es.addEventListener('progress', (event) => {
            try { renderProgress(JSON.parse(event.data)); } catch { /* ignore */ }
        });
        es.addEventListener('open', () => setBanner(null));
        es.addEventListener('error', () => {
            // EventSource 会自动重连，这里只提示
            if (state.jobState === 'downloading') toast(t('msg.disconnected'));
        });
    }

    /* ---------------- 交互 ---------------- */

    async function probe() {
        const url = $('#input-url').value.trim();
        if (!url) {
            toast(t('msg.needUrl'));
            return;
        }

        const saveDir = $('#input-dir').value.trim();
        const saveName = $('#input-name').value.trim();

        setBusy(true);
        state.probe = null;
        state.selected.clear();
        $('#card-tracks').classList.add('hidden');
        $('#log').innerHTML = '';
        resetLogStats();
        resetTasks();

        try {
            const result = await api('/api/probe', {
                url,
                saveDir: saveDir || null,
                saveName: saveName || null,
            });
            state.probe = result;
            state.saveDir = result.saveDir || saveDir || result.tmpDir;
            if (result.saveDir) $('#input-dir').value = result.saveDir;
            state.selected = defaultSelection(result.tracks);
            renderTracks();
            applyState({ state: 'selection' });
        } catch (error) {
            applyState({ state: 'failed', message: error.message });
            setBanner('error', t('msg.probeFailed', { msg: error.message }));
        } finally {
            setBusy(false);
        }
    }

    async function start() {
        if (!state.probe) return;
        const ids = Array.from(state.selected);
        if (ids.length === 0) {
            toast(t('msg.needSelection'));
            return;
        }

        try {
            resetTasks();
            const result = await api('/api/start', { trackIds: ids });
            if (result && result.state) applyState(result);
            else applyState({ state: 'downloading' });
        } catch (error) {
            toast(error.message);
        }
    }

    async function cancel() {
        try {
            // 状态完全由服务端 SSE 推送（canceling → canceled），避免本地覆盖造成回退
            await api('/api/cancel', {});
            toast(t('msg.cancelRequested'));
        } catch (error) {
            toast(error.message);
        }
    }

    async function checkDir() {
        const dir = $('#input-dir').value.trim();
        const hint = $('#dir-hint');
        hint.className = 'hint';
        if (!dir) {
            hint.classList.add('error');
            hint.textContent = t('msg.dirRequired');
            return;
        }

        try {
            const result = await api('/api/fs/validate', { path: dir });
            if (result.ok) {
                hint.classList.add('ok');
                hint.textContent = t('msg.dirOk');
            } else {
                hint.classList.add('error');
                if (result.error === 'not-exists') hint.textContent = t('msg.dirMissing');
                else if (result.error === 'path-required') hint.textContent = t('msg.dirRequired');
                else hint.textContent = t('msg.dirNotWritable', { msg: result.error || '' });
            }
        } catch (error) {
            hint.classList.add('error');
            hint.textContent = error.message;
        }
    }

    async function openFolder() {
        const dir = ($('#input-dir').value.trim() || state.saveDir || (state.info && state.info.defaultSaveDir) || '');
        if (!dir) {
            toast(t('msg.dirRequired'));
            return;
        }
        try {
            await api('/api/open-folder', { path: dir });
        } catch {
            toast(t('msg.openDirFailed'));
        }
    }

    function newTask() {
        state.probe = null;
        state.selected.clear();
        state.jobState = 'idle';
        setBanner(null);
        resetTasks();
        $('#card-tracks').classList.add('hidden');
        $('#card-progress').classList.add('hidden');
        $('#log').innerHTML = '';
        resetLogStats();
        renderJobState();
    }

    async function shutdown() {
        if (!confirm(t('msg.exitConfirm'))) return;
        try {
            await api('/api/shutdown', {});
            document.body.innerHTML = '<div style="padding:60px;text-align:center;color:#9aa3af;font-family:Segoe UI,sans-serif">'
                + 'N_m3u8DL-RE GUI ' + t('state.idle') + '</div>';
        } catch (error) {
            toast(error.message);
        }
    }

    /* ---------------- 初始化 ---------------- */

    function bind() {
        $('#lang').value = state.lang;
        $('#lang').addEventListener('change', (event) => {
            state.lang = event.target.value;
            localStorage.setItem('re-lang', state.lang);
            applyI18n();
        });

        $('#btn-probe').addEventListener('click', probe);
        $('#btn-start').addEventListener('click', start);
        $('#btn-cancel').addEventListener('click', cancel);
        $('#btn-check-dir').addEventListener('click', checkDir);
        $('#btn-open-dir').addEventListener('click', openFolder);
        $('#btn-open-output').addEventListener('click', openFolder);
        $('#btn-new-task').addEventListener('click', newTask);
        $('#btn-shutdown').addEventListener('click', shutdown);
        $('#btn-clear-log').addEventListener('click', () => {
            $('#log').innerHTML = '';
            resetLogStats();
        });

        // 日志级别筛选：纯前端过滤，不影响数据接收
        document.querySelectorAll('#log-filter .chip').forEach((chip) => {
            chip.addEventListener('click', () => {
                document.querySelectorAll('#log-filter .chip').forEach((x) => {
                    x.classList.toggle('active', x === chip);
                });
                $('#log').dataset.filter = chip.dataset.level;
                if ($('#log-autoscroll').checked) {
                    const box = $('#log');
                    box.scrollTop = box.scrollHeight;
                }
            });
        });
        $('#btn-select-all').addEventListener('click', () => {
            if (!state.probe) return;
            state.selected = new Set(state.probe.tracks.map((x) => x.id));
            renderTracks();
        });
        $('#btn-select-none').addEventListener('click', () => {
            state.selected.clear();
            renderTracks();
        });

        $('#input-url').addEventListener('keydown', (event) => {
            if (event.key === 'Enter') probe();
        });
    }

    async function init() {
        bind();
        applyI18n();
        renderJobState();
        $('#footer-host').textContent = location.host;

        try {
            state.info = await api('/api/info');
            $('#version').textContent = 'v' + state.info.version;
            $('#footer-version').textContent = 'v' + state.info.version;
            const ffmpeg = $('#ffmpeg');
            ffmpeg.textContent = 'ffmpeg: ' + (state.info.ffmpegFound ? 'OK' : 'missing');
            ffmpeg.className = 'badge ' + (state.info.ffmpegFound ? 'ok' : 'error');
            if (state.info.defaultSaveDir) {
                $('#input-dir').value = state.info.defaultSaveDir;
                state.saveDir = state.info.defaultSaveDir;
            }
        } catch { /* 忽略 */ }

        try {
            const status = await api('/api/status');
            if (status && status.state) {
                state.jobState = status.state;
                renderJobState();
            }
        } catch { /* 忽略 */ }

        connectEvents();
    }

    init();
})();
