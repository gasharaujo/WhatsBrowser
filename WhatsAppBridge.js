(function (request) {
    'use strict';
    const whatsappOrigin = 'https://web.whatsapp.com';
    const checkingFrameChoice = request.action === 'interaction-frame-choice-status';
    const inFlowFrame = checkingFrameChoice || request.action === 'interaction-frame-controls' || request.action === 'interaction-frame-pick';
    if (inFlowFrame) {
        const ancestors = location.ancestorOrigins;
        if (window === window.top || ancestors[ancestors.length - 1] !== whatsappOrigin || location.origin !== request.origin ||
            request.path.reduce((parent, index) => parent?.frames[index], window.top) !== window)
            return null;
    } else if (location.origin !== whatsappOrigin) return { state: 'outside' };
    const stateSlot = Symbol.for('WhatsBrowser.bridge');
    const state = window[stateSlot] ??= {};
    if (request.action === 'attachment-release') {
        if (state.attachment?.token === request.token) {
            state.attachment.captureCleanup?.();
            delete state.attachment;
        }
        return { state: 'ready' };
    }
    const attachmentAction = request.action.startsWith('attachment-');
    const attachmentJob = attachmentAction && state.attachment?.token === request.token ? state.attachment : null;
    const visible = (node) => node?.getClientRects().length > 0;
    const first = (root, selectors) => {
        for (const selector of selectors) {
            const node = [...(root?.querySelectorAll(selector) ?? [])].find(visible);
            if (node) return node;
        }
        return null;
    };
    const flowSurface = '[data-testid*="flow-dialog" i], [data-testid*="flow-screen" i], [data-testid*="flow-modal" i], ' +
        '[data-testid*="flow-container" i], [data-testid*="flow-renderer" i], [data-testid*="wa-flow" i], [data-flow-screen]';
    const dialogSelectors = `[role="dialog"], dialog[open], [aria-modal="true"], [data-animate-modal-popup], [role="listbox"], [role="menu"], ${flowSurface}, ` +
        '[data-testid*="list-message-options" i], [data-testid*="list-message-modal" i], ' +
        '[data-testid*="list-picker" i], [data-testid*="single-select-modal" i], [data-testid*="list-message-drawer" i]';
    const activeInteraction = state.interaction;
    const diagnosticProbe = request.action === 'diagnostic-probe';
    const mainSelectors = ['#main', '[data-testid="conversation-panel-wrapper"]', '[data-testid="conversation-panel"]'];
    const isInteractionRead = !inFlowFrame && (diagnosticProbe || request.action.startsWith('interaction-') || request.action.startsWith('watch-'));
    const trackedForm = activeInteraction?.mode === 'flow' && visible(activeInteraction.root) &&
        !activeInteraction.root.closest('[aria-hidden="true"]') ? activeInteraction.root : null;
    const flowDrawer = isInteractionRead ? trackedForm || findFlowDrawer() : null;
    const modalRoots = () => [...document.querySelectorAll(dialogSelectors)].filter(root => visible(root) && !root.closest('[aria-hidden="true"]'));
    const activeDialogs = () => [...new Set([...modalRoots(), ...(flowDrawer ? [flowDrawer] : [])])];
    const formOverlay = isInteractionRead && (activeInteraction?.mode === 'flow' &&
        (visible(activeInteraction.root) || activeDialogs().some((root) => !activeInteraction.previousDialogs?.has(root))) ||
        flowDrawer || modalRoots().some((root) => root.matches(flowSurface) || root.querySelector(flowSurface)));
    const menuOverlay = isInteractionRead && activeInteraction?.mode === 'menu' &&
        (visible(activeInteraction.root) || modalRoots().some(root => !activeInteraction.previousDialogs?.has(root)));
    const interactionOverlay = formOverlay || menuOverlay || Boolean(attachmentJob);
    const main = first(document, mainSelectors) ||
        (interactionOverlay ? document.querySelector(mainSelectors.join(',')) : null);
    const editable = '[contenteditable="true"]';
    const editor = first(main || document, [
        `footer ${editable}[data-tab="10"]`,
        `[data-testid="conversation-compose-box-input"]${editable}`,
        `[data-testid="conversation-compose-box-input"] ${editable}`,
        `footer ${editable}[role="textbox"]`,
        `[data-testid="conversation-compose-box"] ${editable}`,
        `footer ${editable}`,
        ...(main ? [`${editable}[data-lexical-editor="true"][role="textbox"]`] : []),
    ]) || (interactionOverlay ? main?.querySelector(`footer ${editable}, [data-testid="conversation-compose-box"] ${editable}`) : null);
    const panel = main || editor?.closest('main, [role="main"]') || editor?.closest('footer')?.parentElement;
    const standalonePreview = request.action === 'interaction-preview' && Boolean(formOverlay);
    if ((!panel || !editor) && !standalonePreview && !inFlowFrame && !diagnosticProbe && !attachmentJob) return { state: 'no-chat' };
    const composer = editor?.closest('[data-testid="conversation-compose-box"]');
    const footer = editor?.closest('footer') || composer || panel;
    const header = first(panel, ['header', '[data-testid="conversation-panel-header"]']) || (interactionOverlay ? panel?.querySelector('header') : null);
    const titleNode = first(header, ['[data-testid="conversation-info-header-chat-title"]', 'span[title]', 'span[dir="auto"]']) ||
        (interactionOverlay ? header?.querySelector('[data-testid="conversation-info-header-chat-title"], span[title], span[dir="auto"]') : null);
    const title = (titleNode?.getAttribute('title') || titleNode?.textContent || '').trim().slice(0, 120);
    const selectedChat = document.querySelector('#pane-side [aria-selected="true"], #pane-side [aria-current="true"]');
    const selectedKey = selectedChat?.getAttribute('data-id') || '';
    const directionSelector = '.message-in, .message-out';
    const nativeSelector = '[data-id^="false_"], [data-id^="true_"], [data-message-id]';
    const clean = (text) => (text || '').replace(/\r\n?/g, '\n').replace(/[\u200B\u2060\uFEFF]/g, '').replace(/\u00a0/g, ' ').trim();
    const oneLine = (text) => clean(text).replace(/\s+/g, ' ');
    const messageContainer = '[data-testid="msg-container"], [data-testid="message-container"]';
    const messageChrome = 'blockquote, [aria-hidden="true"], [data-testid*="quoted" i], [data-testid*="quote-message" i], ' +
        '[data-testid*="msg-meta" i], [data-testid*="msg-time" i], [data-testid*="message-time" i], ' +
        '[data-testid*="msg-menu" i], [data-testid*="url-preview" i], [data-testid*="reaction" i]';
    const excluded = `a[href], ${messageChrome}`;
    const labelOf = (node) => clean(node.innerText || node.getAttribute('aria-label') || node.getAttribute('title') || node.textContent).slice(0, 250);
    const enabled = (node) => visible(node) && !node.disabled && node.getAttribute('aria-disabled') !== 'true';
    function hitPoint(node) {
        const bounds = node.getBoundingClientRect();
        const left = Math.max(0, bounds.left), right = Math.min(innerWidth, bounds.right);
        const top = Math.max(0, bounds.top), bottom = Math.min(innerHeight, bounds.bottom);
        if (right <= left || bottom <= top) return null;
        for (const dy of [.5, .25, .75, .1, .9]) for (const dx of [.5, .25, .75, .1, .9]) {
            const x = left + (right - left) * dx, y = top + (bottom - top) * dy;
            if (node.contains(document.elementFromPoint(x, y))) return { x, y };
        }
        return null;
    }
    const controls = 'button, [role="button"], [role="option"], [role="radio"], [role="checkbox"], [role="menuitem"], [role="menuitemradio"]';
    const menuMarker = '[data-testid*="list-button" i], [data-testid*="list-cta" i], [data-testid*="list-msg-cta" i], ' +
        '[data-testid*="list-message-button" i], [data-testid*="list-msg-button" i], [data-testid*="list-message-cta" i], ' +
        '[data-testid*="single-select-button" i], [data-testid*="singleselectbutton" i], [data-button-type="list" i], ' +
        '[data-button-type="single_select" i], [data-button-type="single-select" i], [data-action-type="single_select" i], ' +
        '[data-action-type="single-select" i], [data-action-type="list" i], [data-testid*="list-launch" i]';
    const flowMarker = '[data-testid*="flow-button" i], [data-testid*="flow-cta" i], [data-testid*="flow-launch" i], ' +
        '[data-button-type="flow" i], [data-action-type="flow" i], [data-interactive-type="flow" i]';
    const quickMarker = '[data-testid*="quick-reply" i], [data-testid*="reply-button" i], [data-button-type="quick_reply" i], [data-testid*="interactive-button" i]';
    const actionMarker = `${menuMarker}, ${flowMarker}, ${quickMarker}`;
    const semanticButton = 'button, [role="button"], [tabindex="0"], [data-tab], [aria-haspopup], [aria-controls]';
    const clickable = `${semanticButton}, ${actionMarker}`;
    const iconSelector = '[data-icon], [data-testid*="icon" i]';
    const messageIconSelector = `${iconSelector}, svg[aria-label], svg title, svg use`;
    const iconNames = (node) => [node.getAttribute('data-icon'), node.getAttribute('data-testid'), node.getAttribute('aria-label'),
        node.getAttribute('href'), node.getAttribute('xlink:href'), node.matches('svg title') ? node.textContent : null].filter(Boolean);
    const menuCaption = /^(?:(?:ver|veja|abrir|mostrar|visualizar) (?:a |o |as )?(?:lista|menu|(?:mais )?op[çc][õo]es)|(?:escolha|escolher|selecionar|selecione) (?:uma |a |um |o )?(?:op[çc][ãa]o|item)|(?:view|open|show) (?:the )?(?:list|menu|(?:more )?options)|(?:choose|select) (?:an? )?(?:option|item))[.!…]?$/i;
    const opensMenu = (caption) => menuCaption.test(oneLine(caption));
    const menuPrompt = /^(?:escolher|escolha|selecionar|selecione|ver|visualizar|mostrar|choose|select|view)\s/i;
    const flowCaption = /^(?:(?:abrir|iniciar|preencher|responder|continuar)\s+(?:(?:o|a)\s+)?(?:formulário|cadastro|ficha)|open form|open flow|fill out form|ver resposta|view response)$/i;
    const flowStartCaption = /^(?:começar|iniciar|start|begin)$/i;
    const markedQuickReply = '[data-button-type="quick_reply" i], [data-testid*="quick-reply" i]';
    const flowInstructions = (text) => /\b(?:preencha|responda|informe)\b/i.test(text) &&
        /\b(?:formulário|dados (?:do|da) (?:veículo|cliente|vendedor))\b/i.test(text);
    const menuIcon = /(?:^|[\s_:#-])(?:list|listmessage|single[-_ ]?select)(?:[\s_:#-]|$)/i;
    const isMenuIcon = (node) => iconNames(node).some((name) => menuIcon.test(name));
    const menuItems = '[data-testid*="list-message-row" i], [data-testid*="list-row" i], [data-testid*="list-message-item" i], ' +
        '[data-testid*="single-select-item" i], [role="option"], [role="radio"], [role="menuitem"], [role="menuitemradio"]';
    const menuRows = `${menuItems}, input[type="radio"]`;
    const captionNodes = (scope, messageScope = scope) => [...scope.querySelectorAll('span, div')].filter((node) => {
        const text = oneLine(node.textContent);
        return text.length <= 60 && (opensMenu(text) || flowCaption.test(text) ||
            flowStartCaption.test(text) && flowInstructions(oneLine(messageScope.textContent)) ||
            menuPrompt.test(text) && (node.querySelector('svg') || node.parentElement?.querySelector('svg')));
    });
    const actionExclusions = ` ${excluded}, header, footer, ${dialogSelectors}`;

    function findFlowDrawer() {
        const field = 'input:not([type="hidden"], [type="radio"], [type="checkbox"], [type="search"], [type="submit"]), ' +
            'textarea, select, [contenteditable="true"], [role="textbox"], [role="combobox"], [role="spinbutton"]';
        const excluded = '#pane-side, footer, [data-testid*="compose" i], [data-testid*="search" i], [aria-hidden="true"]';
        const closeControl = 'button, [role="button"], [tabindex="0"], [data-tab]';
        const candidates = [...document.querySelectorAll(`${field}, iframe`)]
            .filter(node => visible(node) && !node.closest(excluded));
        const found = new Map();
        for (const anchor of candidates) {
            for (let box = anchor.parentElement, depth = 0; box && box !== document.body && depth < 12; box = box.parentElement, depth++) {
                if (found.has(box)) break;
                if (box.querySelector('#pane-side, footer [contenteditable="true"], [data-testid="conversation-compose-box-input"]')) break;
                if (box.closest('[aria-hidden="true"]')) break;
                const rect = box.getBoundingClientRect();
                if (rect.width < Math.min(220, innerWidth * .45) || rect.height < Math.min(340, innerHeight * .55) ||
                    rect.right < innerWidth - 72 || rect.top > Math.min(145, innerHeight * .2) ||
                    rect.bottom < innerHeight * .72) continue;
                const toolbar = [...box.querySelectorAll(closeControl)].filter(node => {
                    const button = node.getBoundingClientRect();
                    return button.width > 0 && button.height > 0 && button.top >= rect.top - 4 && button.top < rect.top + 100 &&
                        button.left >= rect.left + rect.width * .55 && button.right <= rect.right + 8;
                });
                const hasClose = toolbar.some(node => {
                    const label = node.getAttribute('aria-label') || node.getAttribute('title') || node.textContent;
                    return /^(?:fechar|close|dismiss)(?:\b| )|^[×✕]$/i.test((label || '').trim()) ||
                        node.matches('[data-icon="x"], [data-icon*="close" i], [data-testid*="close" i]') ||
                        node.querySelector('[data-icon="x"], [data-icon*="close" i], [data-testid*="close" i]');
                });
                const contentFields = [...box.querySelectorAll(field)].filter(node => visible(node) && !node.closest(excluded));
                const heading = box.querySelector('h1, h2, h3, [role="heading"], [data-testid*="heading" i], [data-testid*="screen-title" i]');
                const progress = box.querySelector('progress, [role="progressbar"], [data-testid*="progress" i]');
                const isFrame = anchor.tagName === 'IFRAME';
                const form = box.matches('form') || box.querySelector('form, [role="form"]');
                if (!(hasClose || toolbar.length >= 2 && (heading || progress)) ||
                    !(isFrame || contentFields.length >= 2 || contentFields.length === 1 && (heading || progress || form))) continue;
                found.set(box, rect.width * rect.height);
                break;
            }
        }
        return [...found].sort((a, b) => a[1] - b[1])[0]?.[0];
    }
    function plainControl(node) {
        if (!node.matches('div, span') || node.closest(actionExclusions) || node.closest(`button, [role="button"], ${actionMarker}`) ||
            node.matches(`${directionSelector}, ${nativeSelector}, ${messageContainer}`) || node.querySelector(clickable)) return false;
        const text = clean(node.textContent);
        if (!text || text.length > 100 || /\n|^\d{1,2}:\d{2}$/.test(text)) return false;
        return typeof node.onclick === 'function' || (getComputedStyle(node).cursor === 'pointer' &&
            node.offsetWidth >= 100 && node.offsetHeight >= 20 && node.offsetHeight <= 66 && getComputedStyle(node).textAlign === 'center');
    }

    function content(scope, controls, useLastTextSpan = false) {
        const blocked = (node) => controls.some((item) => item.node.contains(node)) ||
            node.matches(messageChrome) || node.matches('button, [role="button"], input, video, audio, svg, script, style');
        const body = first(scope, [
            '[data-testid*="interactive" i][data-testid*="body" i]',
            '[data-testid*="list-message-body" i], [data-testid*="template-body" i], [data-testid*="button-message-body" i]',
            '[data-testid="message-body"], [data-testid="msg-body"], [data-testid="msg-text"]',
        ]);
        let text = body && !blocked(body) && !body.closest(messageChrome) && !body.closest('button, [role="button"]') ? body : null;
        if (!text && useLastTextSpan && !controls.length) {
            text = [...scope.querySelectorAll('[data-testid="selectable-text"], span.selectable-text, .copyable-text[dir="auto"]')]
                .findLast((node) => visible(node) && !node.closest(messageChrome) && !node.closest('button, [role="button"]'));
        }
        if (text && !text.querySelector(messageChrome) && !controls.some((item) => text.contains(item.node))) {
            const rendered = clean(text.innerText);
            const stored = clean(text.textContent);
            return stored.includes('\n') && !rendered.includes('\n') ? stored : rendered || stored;
        }

        const preformatted = [...scope.querySelectorAll('[data-pre-plain-text]')]
            .find((node) => visible(node) && !node.closest(messageChrome) && !blocked(node));
        const wrapper = text || preformatted || scope;
        const pieces = [];
        function append(node) {
            if (node.nodeType === Node.TEXT_NODE) {
                pieces.push(node.textContent.replace(/\s+/g, ' '));
                return;
            }
            if (node.nodeType !== Node.ELEMENT_NODE || node !== wrapper && blocked(node)) return;
            const style = getComputedStyle(node);
            if (style.display === 'none' || style.visibility === 'hidden') return;
            if (node.tagName === 'BR') { pieces.push('\n'); return; }
            if (node.tagName === 'IMG' && node.alt && node.closest('[data-testid*="emoji" i], .emoji')) {
                pieces.push(node.alt);
                return;
            }
            const block = node !== wrapper && /^(block|flex|grid|list-item|table)/.test(style.display);
            if (block) pieces.push('\n');
            for (const child of node.childNodes) append(child);
            if (block) pieces.push('\n');
        }
        append(wrapper);
        return clean(pieces.join('').replace(/[ \t]*\n[ \t]*/g, '\n').replace(/\n+/g, '\n'));
    }

    function identify(element) {
        const native = element.matches(nativeSelector) ? element : element.closest(nativeSelector) || element.querySelector(nativeSelector);
        const id = native?.getAttribute('data-id') || native?.getAttribute('data-message-id') || '';
        const parts = /^(true|false)_(.+?@[^_]+)_/.exec(id);
        const direction = element.closest(directionSelector) || element.querySelector(directionSelector);
        const tail = !direction && !parts ? element.querySelector('[data-icon="tail-in"], [data-icon="tail-out"], [data-testid="tail-in"], [data-testid="tail-out"]') : null;
        const incoming = direction ? direction.classList.contains('message-in') :
            id.startsWith('false_') ? true : id.startsWith('true_') ? false : tail ? (tail.getAttribute('data-icon') || tail.getAttribute('data-testid')) === 'tail-in' : null;
        let scope = native && (!direction || native.contains(direction)) ? native : direction || element;
        const singleMessage = (wrapper) => !wrapper.querySelector('header, footer, [role="log"], [role="grid"]') &&
            [...wrapper.querySelectorAll(nativeSelector)].every((node) => node === native || scope.contains(node)) &&
            [...wrapper.querySelectorAll(directionSelector)].every((node) => node === direction || scope.contains(node)) &&
            [...wrapper.querySelectorAll(messageContainer)].every((node) => scope.contains(node) || node.contains(scope));
        const wrapper = scope.closest(messageContainer);
        if (wrapper && singleMessage(wrapper)) scope = wrapper;
        for (let parent = scope.parentElement, depth = 0; parent && parent !== panel && depth < 4; parent = parent.parentElement, depth++) {
            if (parent.childElementCount > 8 || !singleMessage(parent)) break;
            const siblingActions = [...parent.children].some((node) => !node.contains(scope) && !node.closest(excluded) &&
                (node.matches(clickable) || node.querySelector(clickable) || opensMenu(labelOf(node)) ||
                    captionNodes(node, scope).length || plainControl(node) || [...node.querySelectorAll('div, span')].some(plainControl)));
            if (siblingActions) scope = parent;
        }
        const row = [direction, scope, element].find(visible) || [...scope.children].find(visible);
        return { id, key: parts?.[2] || '', row, scope, incoming };
    }

    function readRows() {
        const rows = new Map();
        const fallbackCounts = new Map();
        const elements = new Set();
        const represented = (node) => {
            for (let parent = node; parent && parent !== panel; parent = parent.parentElement)
                if (elements.has(parent)) return true;
            return false;
        };
        function remember({ id, key, row, scope, incoming }, controls, text) {
            elements.add(scope);
            const label = (scope.matches('[data-pre-plain-text]') ? scope : scope.querySelector('[data-pre-plain-text]'))
                ?.getAttribute('data-pre-plain-text')?.trim() || '';
            let rowId = id;
            if (!rowId) {
                const signature = `${incoming}:${label}:${text.length}:${text.slice(0, 90)}:${text.slice(-60)}`;
                const nth = (fallbackCounts.get(signature) || 0) + 1;
                fallbackCounts.set(signature, nth);
                rowId = `dom:${signature}:${nth}`;
            }
            const options = incoming ? controls.filter((item) => enabled(item.node)) : [];
            rows.set(rowId, { id: rowId, key, incoming, element: row, scope, label, text, options });
        }
        for (const element of panel.querySelectorAll(`${directionSelector}, ${nativeSelector}, ${messageContainer}`)) {
            if (footer !== panel && footer.contains(element)) continue;
            const message = identify(element);
            if (!message.row || message.incoming === null || elements.has(message.scope) || message.id && rows.has(message.id)) continue;
            const controls = messageControls(message.scope);
            // With no native ID, use the same body before the CTA mounts and after it becomes disabled.
            remember(message, controls, content(message.scope, controls, Boolean(message.id)));
        }
        const unmarked = [...panel.querySelectorAll(`${clickable}, div, span`)].filter((node) =>
            !node.closest(actionExclusions) && !represented(node) &&
            (node.matches(clickable) || plainControl(node)));
        for (const control of [...new Set([...unmarked, ...captionNodes(panel)])].slice(-120)) {
            if (!visible(control) || control.closest(actionExclusions) || represented(control)) continue;
            const card = unmarkedCard(control);
            if (card && !elements.has(card.scope) && (!card.id || !rows.has(card.id))) remember(card, card.controls, card.text);
        }
        return [...rows.values()].sort((a, b) =>
            a.element === b.element ? 0 : a.element.compareDocumentPosition(b.element) & Node.DOCUMENT_POSITION_FOLLOWING ? -1 : 1);
    }

    function unmarkedCard(caption) {
        const surface = panel.getBoundingClientRect();
        for (let scope = caption.parentElement, depth = 0; scope && scope !== panel && depth < 7; scope = scope.parentElement, depth++) {
            if (scope.querySelector('header, footer, [role="log"], [role="grid"], [role="listbox"]') ||
                scope.querySelectorAll(`${nativeSelector}, ${directionSelector}, ${messageContainer}`).length > 3) break;
            const controls = messageControls(scope);
            const trigger = controls.find((item) => item.node.contains(caption));
            if (!trigger) continue;
            const aligned = controls[0].node.getBoundingClientRect();
            const body = [...scope.querySelectorAll('[data-pre-plain-text], [data-testid*="message-body" i]'), ...scope.children]
                .find((node) => !controls.some((item) => node.contains(item.node) || item.node.contains(node)) &&
                    !node.closest(messageChrome) && visible(node) && clean(node.textContent).length >= 8 &&
                    (node.compareDocumentPosition(controls[0].node) & Node.DOCUMENT_POSITION_FOLLOWING) &&
                    compatibleCardBody(node.getBoundingClientRect(), aligned));
            if (!body) continue;
            const text = content(scope, controls);
            if (!text || opensMenu(text)) continue;
            const onIncomingSide = surface.right - aligned.right - (aligned.left - surface.left) > 24;
            const message = identify(scope);
            if (message.incoming === false || message.incoming === null && !onIncomingSide) return null;
            return { ...message, scope, row: visible(scope) ? scope : trigger.node, incoming: true, text, controls };
        }
        return null;
    }

    function compatibleCardBody(body, action) {
        const gap = action.top - body.bottom;
        return gap >= -4 && gap <= 48 && body.right > action.left && body.left < action.right;
    }

    const previewingForm = standalonePreview;
    const rows = panel && editor && !previewingForm && !inFlowFrame ? readRows() : [];
    const key = rows.findLast((row) => row.key)?.key || selectedKey;
    const anchor = rows.findLast((row) => row.key)?.id;
    const target = { key, title, panel, header, selectedChat, anchor };
    const identified = Boolean(key || title && header);
    const sameChat = (before) => {
        if (!before) return false;
        if (before.key && key && before.key === key) return !before.title || !title || before.title === title;
        const sameSurface = Boolean(title && before.title === title &&
            (before.panel === panel && before.header === header || before.selectedChat && before.selectedChat === selectedChat) &&
            (!selectedChat || !before.selectedChat || selectedChat === before.selectedChat));
        if (before.key && key)
            return sameSurface && Boolean(before.anchor && rows.some((row) => row.id === before.anchor));
        return sameSurface;
    };
    function nearEnd() {
        for (let node = rows.at(-1)?.element.parentElement; node && node !== panel; node = node.parentElement) {
            const overflow = node.scrollHeight - node.clientHeight;
            const style = getComputedStyle(node);
            if (overflow > 45 && /auto|scroll/.test(style.overflowY)) {
                if (node.scrollTop < 0 || style.flexDirection === 'column-reverse') return Math.abs(node.scrollTop) < 135;
                const last = rows.at(-1).element.getBoundingClientRect();
                const viewport = node.getBoundingClientRect();
                return overflow - node.scrollTop < 135 || last.bottom > viewport.top && last.bottom <= viewport.bottom + 20;
            }
        }
        return true;
    }

    function messageControls(scope) {
        const options = [];
        const captions = new Set(captionNodes(scope));
        const candidates = new Set([...scope.querySelectorAll(`${clickable}, ${messageIconSelector}`), ...captions,
            ...[...scope.querySelectorAll('div, span')].filter(plainControl)]);
        for (const candidate of candidates) {
            let ancestor = plainControl(candidate) ? candidate : candidate.closest(clickable);
            const listIcon = candidate.matches(messageIconSelector) && isMenuIcon(candidate);
            if (!ancestor && (listIcon || captions.has(candidate))) {
                const caption = captions.has(candidate) ? clean(candidate.textContent) : "";
                let handler = null;
                for (let parent = candidate, depth = 0; parent && parent !== scope && depth < 5; parent = parent.parentElement, depth++) {
                    const text = clean(parent.textContent);
                    if (caption && text !== caption || !caption && text.length > 250) break;
                    if (!text) continue;
                    if (typeof parent.onclick === 'function') handler = parent;
                    if (getComputedStyle(parent).cursor === 'pointer' || caption && parent.querySelector('svg')) ancestor = parent;
                }
                ancestor = handler || ancestor;
            }
            const node = ancestor && !ancestor.matches(semanticButton) ? first(ancestor, [semanticButton]) || ancestor : ancestor;
            if (!node || node === scope || !scope.contains(node) || !visible(node) || node.closest(excluded) || node.matches('[role="link"]') ||
                options.some((item) => item.node.contains(node) || node.contains(item.node))) continue;
            const label = labelOf(node);
            const testId = `${node.getAttribute('data-testid') || ''} ${node.closest(actionMarker)?.getAttribute('data-testid') || ''}`;
            const icons = [...node.querySelectorAll(iconSelector)].flatMap((icon) =>
                [icon.getAttribute('data-icon'), icon.getAttribute('data-testid')]).filter(Boolean).join(' ');
            const markers = `${testId} ${node.className || ''} ${icons}`;
            if (!label || /msg-menu|context-menu|down-context|reaction|forward|retry|download|play|pause|call|open-link|external-link|cta[-_]?url|location|payment|catalog/i.test(markers) ||
                /^(?:menu (?:d[ae] )?mensagem|mais opções|more options|message menu|encaminhar|forward|reagir|react|baixar|download|ligar|call|abrir link|open link)$/i.test(label)) continue;
            const popup = node.getAttribute('aria-haspopup');
            const controlled = document.getElementById(node.getAttribute('aria-controls') || '');
            const quick = node.closest(markedQuickReply);
            const listIconPresent = [...node.querySelectorAll(messageIconSelector)].some(isMenuIcon);
            const listInstruction = menuPrompt.test(oneLine(label)) &&
                (/\b(?:na lista|da lista|lista a seguir|lista abaixo|from the list|list below)\b/i.test(clean(scope.textContent)) ||
                    node.querySelector('svg') && /\b(?:lista|list|opções|options)\b/i.test(clean(scope.textContent)));
            const formInstruction = flowStartCaption.test(label) && !quick &&
                flowInstructions(oneLine(content(scope, [{ node }])));
            const kind = node.closest(flowMarker) || /(?:^|[\s_-])(?:flows?|form)(?:[\s_-]|$)/i.test(markers) ||
                flowCaption.test(label) || formInstruction ? 'flow' :
                node.closest(menuMarker) || !quick &&
                (listIconPresent || menuIcon.test(markers) || /message[-_ ]menu[-_ ]button|menu[-_ ](?:list|options|button)/i.test(markers) ||
                    /^(?:listbox|menu|true)$/.test(popup) || controlled && isMenuScreen(controlled) || opensMenu(label) || listInstruction)
                    ? 'menu' : 'button';
            if (kind === 'button' && !node.matches(`button, [role="button"], ${quickMarker}`) && !plainControl(node) &&
                !((node.matches('[tabindex="0"], [data-tab]') && typeof node.onclick === 'function')))
                continue;
            options.push({ node, kind, ...optionDetails(node) });
        }
        return options.sort((a, b) => a.node.compareDocumentPosition(b.node) & Node.DOCUMENT_POSITION_FOLLOWING ? -1 : 1).slice(0, 24);
    }

    function isMenuScreen(root) {
        return root.matches('[role="listbox"], [role="menu"], [data-testid*="list-message-"], [data-testid*="list-picker"], [data-testid*="single-select-modal"]') ||
            Boolean(root.querySelector(`${menuRows}, [role="list"] [role="listitem"]`));
    }

    function referenceLabel(node, attribute) {
        return (node.getAttribute(attribute) || '').split(/\s+/).filter(Boolean)
            .map(id => node.getRootNode().getElementById?.(id) || node.ownerDocument.getElementById(id))
            .filter(Boolean).map(labelOf).filter(Boolean).join(' ');
    }

    const formInputs = 'input, textarea, select, [contenteditable="true"], [role="textbox"], [role="searchbox"], ' +
        '[role="spinbutton"], [role="combobox"], [role="radio"], [role="checkbox"], [role="switch"]';
    const cleanField = (name) => clean(name).replace(/\s*\*+\s*$/, '').slice(0, 250);

    function fieldLabel(node, root, nearby = false) {
        const explicit = cleanField(node.getAttribute('aria-label') || referenceLabel(node, 'aria-labelledby') ||
            [...(node.labels || [])].map(labelOf).filter(Boolean).join(' ') || node.getAttribute('data-label'));
        if (explicit) return explicit;
        if (nearby) {
            for (let container = node.parentElement, depth = 0; container && container !== root && depth < 3; container = container.parentElement, depth++) {
                if (container.matches('body, html') ||
                    [...container.querySelectorAll(formInputs)].some(field => field !== node && !field.contains(node) && !node.contains(field))) break;
                const caption = [...container.children].filter((child) => !child.contains(node) && !child.matches(formInputs) &&
                    !child.querySelector(formInputs) && visible(child) &&
                    !child.matches('h1, h2, h3, [role="heading"], progress, [role="progressbar"]') &&
                    (child.matches('label, legend, [data-testid*="label" i], [data-testid*="field-title" i]') ||
                        child.compareDocumentPosition(node) & Node.DOCUMENT_POSITION_FOLLOWING))
                    .map(child => cleanField(labelOf(child))).find(Boolean);
                if (caption && !/\n/.test(caption)) return caption;
            }
        }
        return cleanField(node.getAttribute('placeholder') || node.getAttribute('aria-placeholder') ||
            node.getAttribute('data-placeholder') || node.getAttribute('title') ||
            node.getAttribute('name') || node.getAttribute('data-field-name'));
    }

    function menuItemContext(node, boundary) {
        let item = node;
        const title = oneLine(referenceLabel(node, 'aria-labelledby') || node.getAttribute('aria-label') ||
            clean(node.innerText || node.textContent).split('\n')[0]);
        for (let parent = node.parentElement, depth = 0; parent && parent !== boundary && depth < 4; parent = parent.parentElement, depth++) {
            if (parent.matches('[role="list"], [role="listbox"], [role="group"], ul, ol') ||
                [...parent.querySelectorAll(`${menuRows}, [role="listitem"], button, [role="button"], [tabindex="0"]`)]
                    .some(other => other !== node && !other.contains(node) && !node.contains(other) && visible(other))) break;
            if ([...parent.children].some(child => !child.contains(node) && child.matches('h1, h2, h3, [role="heading"]'))) break;
            if (!visible(parent) || parent.getBoundingClientRect().height > 155) break;
            const text = oneLine(parent.innerText || parent.textContent);
            if (title && !text.startsWith(title)) break;
            if (text) item = parent;
            if (parent.matches('label, li, [role="listitem"], [data-testid*="list-row" i]')) break;
        }
        return item;
    }

    function optionDetails(node, menuItem = false, boundary = null) {
        const context = menuItem ? menuItemContext(node, boundary) : node;
        const description = context.querySelector('[data-testid*="description" i], [data-testid*="subtitle" i], [data-testid*="secondary" i]');
        const referenced = referenceLabel(node, 'aria-describedby') || referenceLabel(context, 'aria-describedby');
        let detail = description && labelOf(description) || referenced;
        const title = context.querySelector('[data-testid*="row-title" i], [data-testid*="list-title" i], [data-testid*="option-title" i], [data-testid*="primary" i]');
        const fullLabel = menuItem ? clean(context.innerText || context.textContent) || labelOf(node) : labelOf(node);
        const accessible = menuItem ? referenceLabel(node, 'aria-labelledby') || node.getAttribute('aria-label') ||
            (node.matches('input') && fieldLabel(node, boundary)) : '';
        let label = title ? labelOf(title) : accessible || (detail && fullLabel.endsWith(detail) ? fullLabel.slice(0, -detail.length).trim() : fullLabel);
        if (menuItem && !detail && !title && !accessible && fullLabel.includes('\n')) {
            const [first, ...rest] = fullLabel.split('\n');
            label = clean(first);
            detail = clean(rest.join('\n'));
        }
        if (menuItem && !detail) {
            const full = oneLine(fullLabel);
            const name = oneLine(label);
            if (name && full.startsWith(name) && full.length > name.length) detail = full.slice(name.length).trim();
        }
        if (menuItem && !detail && !title && !accessible) {
            const segments = [...context.querySelectorAll('[dir="auto"]')].filter(item => !item.querySelector('[dir="auto"]'))
                .map(labelOf).filter(Boolean);
            if (segments.length > 1) [label, detail] = [segments[0], segments.slice(1).join(' ')];
        }
        return { label: oneLine(label).slice(0, 250), description: detail ? oneLine(detail).slice(0, 800) : undefined };
    }

    function embeddedScope(node) {
        if (node.shadowRoot && visible(node)) return node.shadowRoot;
        if (node.tagName === 'IFRAME' && visible(node)) return node.contentDocument?.body;
        return null;
    }

    function screenScopes(root) {
        const scopes = [root];
        for (let index = 0; index < scopes.length; index++) {
            const direct = embeddedScope(scopes[index]);
            if (direct) scopes.push(direct);
            for (const node of scopes[index].querySelectorAll('*')) {
                const embedded = embeddedScope(node);
                if (embedded) scopes.push(embedded);
            }
        }
        return scopes;
    }

    function* formControls(root) {
        const direct = embeddedScope(root);
        if (direct) yield* formControls(direct);
        for (const node of root.querySelectorAll('*')) {
            if (node.matches(`${controls}, ${formInputs}`)) yield node;
            const embedded = embeddedScope(node);
            if (embedded) yield* formControls(embedded);
        }
    }

    const menuSendIcon = '[data-icon="send" i], [data-icon^="send-" i], [data-icon^="wds-ic-send" i], ' +
        '[data-icon^="ic-send" i], [data-testid^="ic-send" i], ' +
        '[data-testid="send" i], [data-testid*="list-send" i], [data-testid*="list-submit" i]';
    const menuConfirmCaption = /^(?:enviar(?: mensagem| resposta| seleção| opção)?|send(?: message| reply| selection| option)?|confirmar|confirm|selecionar|select)$/i;
    const menuConfirmIconName = /^(?:wds-)?ic-send(?:-[a-z0-9]+)*$/i;

    function menuConfirmationLabel(node) {
        const names = [node.getAttribute('aria-label'), referenceLabel(node, 'aria-labelledby'), node.getAttribute('title'), labelOf(node)]
            .map(oneLine);
        const label = names.find(text => menuConfirmCaption.test(text));
        if (label) return label;
        if (names.some(text => menuConfirmIconName.test(text))) return 'Enviar';
        return node.matches(menuSendIcon) || node.querySelector(menuSendIcon) ? 'Enviar' : '';
    }

    function listOptions(root) {
        const list = [];
        const covered = new Set();
        const scopes = screenScopes(root);
        for (const scope of scopes) {
            for (const node of scope.querySelectorAll(`${menuRows}, [role="listitem"], li`)) {
                if (!enabled(node) || node.closest(excluded)) continue;
                const row = node.matches('input[type="radio"]') ?
                    node.closest(`label, [role="listitem"], li, [role="button"], ${menuItems}`) || node :
                    node;
                if (row.matches('input') && row.parentElement?.matches('label')) continue;
                const details = optionDetails(row, true, scope);
                if (!details.label || isClose(details.label) || [...covered].some(item => item.contains(row))) continue;
                covered.add(row);
                list.push({ node: row, kind: 'option', ...details });
            }
            const extras = [...scope.querySelectorAll(`button, [role="button"], [tabindex="0"], [data-tab], div, ${menuSendIcon}`)];
            for (const node of extras) {
                if (!enabled(node) || node.closest(excluded) || [...covered].some(item => item.contains(node) || node.contains(item))) continue;
                if (node.matches(menuSendIcon) && node.parentElement?.closest(semanticButton)) continue;
                const clickableExtra = node.matches('button, [role="button"], [tabindex="0"]') ||
                    typeof node.onclick === 'function' && node.querySelector('svg, input[type="radio"], [aria-checked]') &&
                    !node.querySelector(semanticButton);
                if (!clickableExtra && !node.matches(`[data-tab], ${menuSendIcon}`)) continue;
                const confirmation = menuConfirmationLabel(node);
                if (confirmation) {
                    list.push({ node, kind: 'confirm', label: confirmation });
                    covered.add(node);
                    continue;
                }
                if (!clickableExtra) continue;
                const details = optionDetails(node, true, scope);
                if (!details.label || isClose(details.label) || /^(?:mais opções|more options|⋮|…|\.\.\.)$/i.test(details.label)) continue;
                const iconLabel = menuConfirmIconName.test(details.label);
                list.push({ node, ...details, kind: iconLabel || menuConfirmCaption.test(details.label) ? 'confirm' : 'option',
                    label: iconLabel ? 'Enviar' : details.label });
                covered.add(node);
            }
        }
        return list.sort((a, b) => a.node.compareDocumentPosition(b.node) & Node.DOCUMENT_POSITION_FOLLOWING ? -1 : 1).slice(0, 100);
    }

    const isClose = (label) => /^(?:(?:fechar|close|cancelar|cancel)(?: (?:o |the )?(?:menu|lista|formulário|flow|list|form))?|voltar|back|×)$/i.test(label);
    const closeMenuMarker = '[data-icon="x" i], [data-icon^="wds-ic-close" i], [data-icon="close" i]';
    const menuCloseControl = (node) => isClose(labelOf(node)) || node.matches(closeMenuMarker) || node.querySelector(closeMenuMarker);

    function menuSendButton(root) {
        for (let box = root, depth = 0; box && box !== document.body && depth < 5; box = box.parentElement, depth++) {
            if (panel && box.contains(panel) || box.querySelector('#pane-side, footer [contenteditable="true"]')) break;
            const bounds = box.getBoundingClientRect();
            if (bounds.width < 120 || bounds.height < 98) continue;
            const candidates = new Set();
            for (const icon of box.querySelectorAll('svg')) {
                if (icon.closest(menuRows)) continue;
                for (let node = icon.parentElement; node && node !== box; node = node.parentElement) {
                    const rect = node.getBoundingClientRect();
                    if (rect.width > 96 || rect.height > 96) break;
                    if (rect.width < 32 || rect.height < 32 || Math.abs(rect.width - rect.height) > 12) continue;
                    const right = bounds.right - (rect.left + rect.width / 2);
                    const bottom = bounds.bottom - (rect.top + rect.height / 2);
                    if (right < 0 || right > 100 || bottom < 0 || bottom > 100 || !enabled(node)) continue;
                    const style = getComputedStyle(node);
                    const radius = parseFloat(style.borderTopLeftRadius);
                    if (radius < (style.borderTopLeftRadius.endsWith('%') ? 30 : rect.width / 3)) continue;
                    const [red, green, blue] = (style.backgroundColor.match(/[\d.]+/g) || []).map(Number);
                    if (green > red + 20 && green > blue + 10) {
                        candidates.add(node);
                        break;
                    }
                }
            }
            if (candidates.size === 1) return [...candidates][0];
            if (candidates.size > 1) break;
        }
        return null;
    }

    function menuRoots() {
        const roots = new Set(activeDialogs());
        for (const row of document.querySelectorAll(menuRows)) {
            if (!visible(row) || row.closest(excluded)) continue;
            for (let box = row.parentElement, depth = 0; box && box !== document.body && depth < 8; box = box.parentElement, depth++) {
                if (box.querySelector('#pane-side, footer [contenteditable="true"]')) break;
                if (box.querySelector('h1, h2, h3, [role="heading"], [role="listbox"]') &&
                    [...box.querySelectorAll(clickable)].some(node => enabled(node) && menuCloseControl(node))) {
                    roots.add(box);
                    break;
                }
            }
        }
        return [...roots].sort((a, b) => a.compareDocumentPosition(b) & Node.DOCUMENT_POSITION_FOLLOWING ? -1 : 1);
    }

    function screenOptions(root, mode) {
        if (mode === 'menu') return listOptions(root);
        const list = [];
        for (const node of formControls(root)) {
            if (!visible(node) || node.closest(excluded) || list.some((item) => item.node === node) ||
                !node.matches('input, textarea, select') && node.querySelector('input, textarea, select')) continue;
            const tag = node.tagName;
            if (tag === 'SELECT') {
                const field = fieldLabel(node, root, true);
                const start = list.length;
                for (const option of node.options) {
                    if (!option.disabled && option.value !== '') list.push({ node, kind: 'choice', label: clean(option.label), option,
                        field, fieldType: 'select', fieldValue: option.value });
                }
                if (list.length === start && field) list.push({ node, kind: 'field', label: field, field, fieldType: 'select' });
                continue;
            }
            const type = tag === 'TEXTAREA' ? 'textarea' :
                tag === 'INPUT' && !['hidden', 'radio', 'checkbox', 'submit', 'button', 'reset', 'image', 'file'].includes(node.type) ? node.type :
                node.matches('[role="combobox"]') ? 'select' : node.matches('[role="spinbutton"]') ? 'number' :
                node.matches('[role="textbox"], [role="searchbox"], [contenteditable="true"]') ?
                    node.getAttribute('aria-multiline') === 'true' ? 'textarea' : 'text' : null;
            if (type) {
                const label = fieldLabel(node, root, true);
                if (label) list.push({ node, kind: 'field', label, field: label, fieldType: type });
                continue;
            }
            if (!enabled(node)) continue;
            const details = node.matches('input') ? { label: fieldLabel(node, root) || (node.type === 'submit' ? node.value : '') } : optionDetails(node);
            const { label } = details;
            if (!label || isClose(label) || /^(?:mais opções|more options|⋮|…|\.\.\.)$/i.test(label)) continue;
            if (node.matches(`${controls}, input[type="radio"], input[type="checkbox"], input[type="submit"], [role="switch"]`)) {
                const choice = node.matches('input[type="radio"], [role="radio"]') ? 'radio' :
                    node.matches('input[type="checkbox"], [role="checkbox"], [role="switch"]') ? 'checkbox' : null;
                const group = node.closest('fieldset, [role="radiogroup"], [role="group"]');
                const legend = group?.querySelector('legend');
                const field = choice === 'radio' ? legend && cleanField(labelOf(legend)) || group && fieldLabel(group, root) || node.name || label : label;
                list.push({ node, kind: 'control', ...details, field: choice ? field : undefined,
                    fieldType: choice || undefined, fieldValue: choice && node.value !== 'on' ? node.value : undefined });
            }
        }
        return list.filter((item) => item.label).slice(0, 100);
    }

    function interactionView(ui) {
        const row = rows.find((item) => item.id === ui.rowId);
        const items = ui.root ? screenOptions(ui.root, ui.mode) : row?.options ?? [];
        if (ui.root && ui.mode === 'menu' && !items.some(item => item.kind === 'confirm')) {
            const button = menuSendButton(ui.root);
            if (button) {
                const index = items.findIndex(item => item.node === button);
                const confirmation = { node: button, kind: 'confirm', label: 'Enviar' };
                if (index < 0) items.push(confirmation);
                else items[index] = confirmation;
            }
        }
        const titleNode = ui.root?.querySelector('h1, h2, h3, [role="heading"], [data-testid*="screen-title"]');
        const name = ui.root ? clean(titleNode?.innerText || ui.root.getAttribute('aria-label')) || (ui.mode === 'flow' ? 'WhatsApp Flow' : 'Menu do WhatsApp') :
            title || 'Conversa aberta';
        const options = items.map((item, index) => optionResult(item, index));
        const signature = JSON.stringify([ui.mode, name, options]);
        return { items, interaction: { token: ui.token, kind: ui.mode, title: name, options, signature, text: row?.text ?? '' } };
    }

    function showInteraction(ui, status = 'interaction-ready') {
        const view = interactionView(ui).interaction;
        if (ui.mode === 'flow' && !view.options.some(option => option.field)) {
            const frames = screenScopes(ui.root).flatMap(scope => [...scope.querySelectorAll('iframe')])
                .filter(frame => visible(frame) && !frame.contentDocument);
            if (frames.length) {
                const frame = frames.length === 1 ? frames[0] : null;
                return { state: 'interaction-frame', interaction: view, flowFrame: frame ? locateFlowFrame(frame) : null };
            }
        }
        if (ui.mode === 'message' && !view.options.length)
            return { state: 'interaction-no-options', interaction: view };
        return { state: status, interaction: view };
    }

    function locateFlowFrame(frame) {
        const origin = frame.hasAttribute('srcdoc') ? 'null' : frame.src ? new URL(frame.src).origin : null;
        const path = [];
        for (let child = frame.contentWindow; child && child !== window; child = child.parent) {
            const index = Array.from(child.parent.frames).indexOf(child);
            if (index < 0) return null;
            path.unshift(index);
        }
        return path.length && origin ? { path, origin } : null;
    }

    function screenFrom(ui) {
        const ready = (ui.mode === 'menu' ? menuRoots() : activeDialogs()).filter((root) => !ui.previousDialogs?.has(root))
            .map(root => ({ root, options: screenOptions(root, ui.mode) }));
        if (ui.mode === 'menu') return ready.find(item => item.options.some(option => option.kind === 'option'))?.root;
        const fields = ready.filter(item => item.options.some(option => option.field));
        if (fields.length) return fields.find(item => item.root.matches(flowSurface))?.root ?? fields[0].root;
        if (performance.now() - (ui.openedAt ?? 0) < 500) return null;
        return ready.find(item => item.root.matches(flowSurface) || item.options.length || item.root.querySelector('iframe'))?.root;
    }

    function pickedState(node) {
        if (node.matches('input[type="radio"], input[type="checkbox"]')) return node.checked;
        const aria = node.getAttribute('aria-checked') ?? node.getAttribute('aria-selected') ?? node.getAttribute('aria-pressed');
        if (aria !== null) return aria === 'true';
        const data = node.getAttribute('data-checked') ?? node.getAttribute('data-selected') ?? node.getAttribute('data-state');
        if (['true', 'checked', 'selected'].includes(data)) return true;
        if (['false', 'unchecked', 'unselected'].includes(data)) return false;
        return node.querySelector('input[type="radio"], input[type="checkbox"]')?.checked ?? null;
    }

    function choiceTarget(control, value) {
        if (control.fieldType === 'radio') return true;
        if (control.fieldType === 'checkbox' && ['true', 'false'].includes(value)) return value === 'true';
        return null;
    }

    function setField(control, value) {
        const node = control.node;
        const win = node.ownerDocument.defaultView;
        if (!win || typeof value !== 'string' || value.length > 4096 || !enabled(node) || node.readOnly) return false;
        if (node.isContentEditable) {
            node.focus();
            node.textContent = value;
            node.dispatchEvent(new win.InputEvent('input', { bubbles: true, inputType: 'insertText', data: value }));
            node.dispatchEvent(new win.Event('change', { bubbles: true }));
            return node.textContent === value;
        }
        if (!node.matches('input, textarea')) return false;
        const prototype = node.tagName === 'TEXTAREA' ? win.HTMLTextAreaElement.prototype : win.HTMLInputElement.prototype;
        const setter = Object.getOwnPropertyDescriptor(prototype, 'value')?.set;
        if (!setter || typeof value !== 'string' || value.length > 4096 || node.maxLength >= 0 && value.length > node.maxLength) return false;
        node.focus();
        setter.call(node, value);
        if (node.value !== value) return false;
        node.dispatchEvent(new win.Event('input', { bubbles: true }));
        node.dispatchEvent(new win.Event('change', { bubbles: true }));
        return true;
    }

    function selectFieldChoice(control) {
        const node = control.node;
        const win = node.ownerDocument.defaultView;
        node.value = control.option.value;
        node.dispatchEvent(new win.Event('input', { bubbles: true }));
        node.dispatchEvent(new win.Event('change', { bubbles: true }));
    }

    const optionResult = ({ kind, label, description, field, fieldType, fieldValue }, index) =>
        ({ id: String(index), kind, label, description, field, fieldType, fieldValue });
    if (inFlowFrame) {
        if (!document.body) return null;
        function snapshot() {
            const controls = screenOptions(document.body, 'flow');
            const options = controls.map(optionResult);
            const heading = first(document.body, ['h1, h2, h3, [role="heading"]', '[data-testid*="screen-title" i]']);
            const title = clean(heading?.innerText || document.title).slice(0, 250);
            const fields = options.filter(option => option.field);
            const structure = (fields.length ? fields : options).map(option =>
                [option.kind, option.label, option.field, option.fieldType, option.fieldValue]);
            return { controls, options, title, signature: JSON.stringify([location.pathname, title, structure]) };
        }
        const before = snapshot();
        const reply = ({ options, title, signature }, state) => ({ options, title, signature, state });
        if (request.action === 'interaction-frame-controls')
            return before.options.length ? reply(before, 'interaction-ready') : null;
        if (checkingFrameChoice) {
            const [path, title] = JSON.parse(request.signature);
            if (path !== location.pathname || title !== before.title) return reply(before, 'interaction-frame-changed');
        } else if (before.signature !== request.signature) return reply(before, 'interaction-frame-changed');
        const matches = before.options.filter(item => item.kind === request.option?.kind && item.label === request.option.label &&
            (item.field ?? null) === request.option.field && (item.fieldType ?? null) === request.option.fieldType &&
            (item.fieldValue ?? null) === request.option.fieldValue);
        const option = matches.find(item => item.id === request.option.id) || (matches.length === 1 ? matches[0] : null);
        const control = option && before.controls[Number(option.id)];
        if (checkingFrameChoice) {
            const desired = control ? choiceTarget(control, request.value) : null;
            const marked = desired !== null && pickedState(control.node) === desired;
            return reply(before, marked ? 'interaction-filled' : 'interaction-choice-pending');
        }
        if (!control || !enabled(control.node)) return reply(before, 'interaction-option-missing');
        if (control.kind === 'field') {
            return setField(control, request.value) ? reply(snapshot(), 'interaction-filled') : reply(before, 'interaction-field-error');
        }
        if (control.option) {
            selectFieldChoice(control);
            return reply(snapshot(), 'interaction-filled');
        }
        const desired = choiceTarget(control, request.value);
        if (desired !== null) {
            if (pickedState(control.node) !== desired) control.node.click();
            return control.node.isConnected && pickedState(control.node) === desired
                ? reply(snapshot(), 'interaction-filled') : reply(before, 'interaction-choice-pending');
        }
        control.node.click();
        return reply(before, 'interaction-dispatched');
    }
    const incoming = (row) => row ? {
        id: row.id, text: row.text.slice(0, 8192),
        options: row.options.map(optionResult),
    } : null;
    const current = () => ({ state: 'ready', title, latest: incoming(rows.findLast((row) => row.incoming)) });
    function openScreen() {
        const roots = activeDialogs();
        const flowRoots = roots.filter(root => root === flowDrawer || root.matches(flowSurface) ||
            root.matches('[role="dialog"], [aria-modal="true"]') && !isMenuScreen(root));
        const flow = flowRoots.find(root => screenOptions(root, 'flow').some(item => item.field)) ||
            flowRoots.find(root => root === flowDrawer || root.matches(flowSurface));
        if (flow) return { root: flow, mode: 'flow' };
        const menu = menuRoots().find(root => isMenuScreen(root) && listOptions(root).some(item => item.kind === 'option'));
        return menu ? { root: menu, mode: 'menu' } : null;
    }
    function screenSource(ui, unique = false) {
        if (ui.rowId) return rows.find(item => item.id === ui.rowId);
        const heading = first(ui.root, ['h1, h2, h3, [role="heading"]', '[data-testid*="title" i]']);
        const caption = clean(heading?.innerText || ui.root?.getAttribute('aria-label')).toLocaleLowerCase();
        const matches = (row) => row.incoming && row.options.some(option => option.kind === ui.mode &&
            option.label.toLocaleLowerCase() === caption);
        if (!caption) return undefined;
        const sources = rows.filter(matches);
        return !unique || sources.length === 1 ? sources.at(-1) : undefined;
    }
    const displayed = () => clean(editor.innerText || editor.textContent);
    const focusEditor = () => {
        editor.focus();
        return editor.contains(document.activeElement);
    };

    function sendButton() {
        const selectors = [
            'button[data-testid="compose-btn-send"]', '[data-testid="compose-btn-send"]',
            'button[aria-label="Enviar" i]', 'button[aria-label="Send" i]',
            '[role="button"][aria-label="Enviar" i]', '[role="button"][aria-label="Send" i]',
            'button[aria-label="Enviar mensagem" i]', 'button[aria-label="Send message" i]',
            '[role="button"][aria-label="Enviar mensagem" i]', '[role="button"][aria-label="Send message" i]',
            '[data-icon="send"]', '[data-icon="wds-ic-send-filled"]', '[data-icon="wds-ic-send"]',
        ];
        for (const scope of new Set([footer, composer])) {
            if (!scope) continue;
            for (const selector of selectors) {
                for (const marker of scope.querySelectorAll(selector)) {
                    const button = marker.closest('button, [role="button"]') || marker.closest('[aria-label]');
                    if (button && scope.contains(button) && visible(button) && !button.disabled &&
                        button.getAttribute('aria-disabled') !== 'true') return button;
                }
            }
        }
        return null;
    }

    if (attachmentAction) {
        const attach = 'button, [role="button"], [role="menuitem"], [tabindex="0"], label';
        const previewSelector = '[data-testid*="media-preview" i], [data-testid*="media-editor" i], ' +
            '[data-testid*="document-preview" i], [data-testid*="attachment-preview" i], [data-testid*="media-compose" i]';
        const names = (node) => [labelOf(node), node.getAttribute('title'), node.getAttribute('aria-label')].filter(Boolean);
        const controlsBy = (root, caption, markers) => {
            const nodes = new Set();
            for (const element of root?.querySelectorAll(`${attach}, ${markers}`) ?? []) {
                if (!element.matches(markers) && !names(element).some(label => caption.test(label))) continue;
                const node = element.closest(attach);
                if (node && root.contains(node) && enabled(node)) nodes.add(node);
            }
            return [...nodes].filter(node => ![...nodes].some(other => other !== node && node.contains(other) && other.matches('button, [role="button"]')));
        };
        const documents = () => controlsBy(document, /^(?:documentos?|documents?)$/i, '[data-testid="mi-attach-document"]');
        const sendControls = () => controlsBy(document, /^(?:enviar|send)(?: mensagem| message)?$/i,
            '[data-icon="send"], [data-icon="wds-ic-send"], [data-icon="wds-ic-send-filled"], [data-testid="media-send"], [data-testid="send"]');
        const previews = () => [...document.querySelectorAll(previewSelector)].filter(visible);
        const containsFiles = (scope, files) => {
            const text = scope.textContent || '';
            const titles = [...scope.querySelectorAll('[title]')].map(node => node.title);
            return files.some(file => text.includes(file) || titles.includes(file));
        };
        if (request.action === 'attachment-start') {
            if (state.watch?.token !== request.watch || !sameChat(state.watch) ||
                request.id && !rows.some(row => row.id === request.id && row.incoming)) return { state: 'chat-changed' };
            if (!nearEnd()) return { state: 'history' };
            if (displayed() || editor.querySelector('img, [contenteditable="false"]')) return { state: 'draft' };
            if (!Array.isArray(request.files) || !request.files.length || !request.files.every(file => typeof file === 'string' && file.length))
                return { state: 'attachment-file-missing' };
            const openers = controlsBy(footer, /^(?:anexar|attach|adicionar anexo|add attachment)$/i,
                '[data-testid="clip"], [data-testid="attach-menu-plus"], [data-icon="clip"], [data-icon="plus-rounded"], [data-icon="wds-ic-plus-rounded"], [data-icon="wds-ic-attach"]');
            if (openers.length !== 1) return { state: 'attachment-button-missing' };
            state.attachment = { ...target, token: request.token, watch: request.watch, files: request.files,
                originalFooter: footer, documents: new Set(documents()), previews: new Set(previews()), sends: new Set(sendControls()),
                outgoing: new Set(rows.filter(row => !row.incoming).map(row => row.id)) };
            openers[0].click();
            return { state: 'attachment-menu' };
        }

        const job = attachmentJob;
        if (!job || state.watch?.token !== job.watch ||
            !(sameChat(job) || job.selectedChat && selectedChat === job.selectedChat && (!title || title === job.title)))
            return { state: 'chat-changed' };
        if (request.action === 'attachment-document' && !job.loading) {
            const options = documents().filter(node => !job.documents.has(node));
            const documentOption = options.length === 1 ? options[0] : null;
            const point = documentOption ? hitPoint(documentOption) : null;
            if (point) {
                // Capture the input invoked by this specific document button before the browser opens its dialog.
                const controller = new AbortController();
                const options = { capture: true, signal: controller.signal };
                job.captureCleanup = () => controller.abort();
                documentOption.addEventListener('click', event => {
                    if (!event.isTrusted || state.attachment !== job) return;
                    document.addEventListener('click', fileEvent => {
                        if (state.attachment !== job || !fileEvent.target.matches?.('input[type="file"]')) return;
                        fileEvent.preventDefault();
                        job.input = fileEvent.target;
                        controller.abort();
                    }, options);
                }, { ...options, once: true });
                setTimeout(job.captureCleanup, 1500);
            }
            return point ? { state: 'click-target', ...point } : { state: 'attachment-wait' };
        }
        if (request.action === 'attachment-load-check') {
            if (!job.input) return { state: 'attachment-wait' };
            job.loading = true;
            return { state: 'attachment-loading', multiple: job.input.multiple };
        }
        if (!job.loading) return { state: 'attachment-could-not-load' };

        const outgoing = rows.filter(row => !row.incoming && !job.outgoing.has(row.id));
        if (job.files.every(file => outgoing.some(row => row.text.includes(file) || containsFiles(row.scope, [file]))))
            return { state: 'sent' };
        if (request.action === 'attachment-send' && !job.submit) {
            const recentlyOpened = previews().filter(root => !job.previews.has(root));
            const buttons = sendControls().filter(node => {
                if (job.sends.has(node) || job.originalFooter?.contains(node)) return false;
                for (let box = node.parentElement, depth = 0; box && box !== document.body && depth < 8; box = box.parentElement, depth++) {
                    if (box.contains(job.originalFooter)) break;
                    if (recentlyOpened.some(preview => box === preview || box.contains(preview)) || containsFiles(box, job.files)) return true;
                }
                return false;
            });
            const button = buttons.length === 1 ? buttons[0] : null;
            const point = button ? hitPoint(button) : null;
            if (!point) return { state: 'attachment-wait' };
            job.submit = button;
            return { state: 'click-target', ...point };
        }
        if (request.action === 'attachment-status' && job.submit)
            return { state: visible(job.submit) || previews().some(root => !job.previews.has(root)) ? 'attachment-wait' : 'attachment-cleared' };
        return { state: 'attachment-unconfirmed' };
    }

    if (diagnosticProbe) {
        // Share only structural measurements and fixed labels. Chat text and arbitrary attributes stay in the page.
        const diagnosticLabels = /^(?:começar|iniciar|start|begin|ver opções|abrir menu|next|continue|continuar|avançar|enviar|send|concluir|submit|fechar|close)$/i;
        const controlShape = (node) => {
            const label = labelOf(node);
            const roles = ['button', 'option', 'menuitem', 'menuitemradio', 'radio', 'checkbox', 'link', 'dialog', 'textbox', 'combobox'];
            const role = node.getAttribute('role');
            const box = node.getBoundingClientRect();
            const styles = getComputedStyle(node);
            return {
                tag: ['BUTTON', 'DIV', 'SPAN', 'A', 'INPUT', 'SELECT', 'TEXTAREA', 'IFRAME'].includes(node.tagName) ? node.tagName : 'OTHER',
                role: roles.includes(role) ? role : null, labelLength: label.length,
                caption: diagnosticLabels.test(label) ? label.toLowerCase() : flowCaption.test(label) ? 'flow-caption' : opensMenu(label) ? 'menu-caption' : null,
                visible: visible(node), enabled: enabled(node), disabled: Boolean(node.disabled), ariaDisabled: node.getAttribute('aria-disabled') === 'true',
                width: Math.round(box.width), height: Math.round(box.height),
                pointer: styles.cursor === 'pointer', centered: styles.textAlign === 'center', handler: typeof node.onclick === 'function',
                nativeButton: node.matches(semanticButton), plainButton: plainControl(node), excluded: Boolean(node.closest(actionExclusions)),
                flowMarker: Boolean(node.closest(flowMarker)), quickMarker: Boolean(node.closest(quickMarker)),
                explicitQuickReply: Boolean(node.closest(markedQuickReply)), menuMarker: Boolean(node.closest(menuMarker)),
                hasPopup: node.hasAttribute('aria-haspopup'), hasControls: node.hasAttribute('aria-controls'),
                hasTabIndex: node.hasAttribute('tabindex'), hasTestId: node.hasAttribute('data-testid'),
                hasIcon: Boolean(node.matches(messageIconSelector) || node.querySelector(messageIconSelector)),
                listIcon: node.matches(messageIconSelector) && isMenuIcon(node) || [...node.querySelectorAll(messageIconSelector)].some(isMenuIcon),
            };
        };
        const candidates = (scope, known = []) => {
            if (!scope) return [];
            const semantic = [...scope.querySelectorAll(clickable)];
            const plausible = [...scope.querySelectorAll('span, div')].filter(node =>
                diagnosticLabels.test(clean(node.textContent)) || plainControl(node));
            return [...new Set([...known, ...semantic.slice(-22), ...plausible.slice(-16)])].slice(-32).map(controlShape);
        };
        const targetRow = request.id ? rows.find(row => row.id === request.id) : null;
        const recent = rows.filter(row => row.incoming).slice(-4);
        const inspect = [...new Set([...(targetRow ? [targetRow] : []), ...recent])].map(row => {
            const parent = row.scope.parentElement;
            const nearby = parent && parent !== panel && parent.childElementCount <= 12 ? candidates(parent).slice(-18) : [];
            return {
                target: row === targetRow, latestIncoming: row === recent.at(-1), incoming: row.incoming, hasNativeId: Boolean(row.key),
                textLength: row.text.length, rawLength: row.scope.textContent.length,
                textLooksLikeForm: flowInstructions(oneLine(row.text)), scopeLooksLikeForm: flowInstructions(oneLine(row.scope.textContent)),
                scopeIsMessageContainer: row.scope.matches(messageContainer), scopeIsNative: row.scope.matches(nativeSelector),
                scopeHasIgnoredContent: Boolean(row.scope.querySelector(messageChrome)),
                options: row.options.map(option => ({ kind: option.kind, control: controlShape(option.node) })),
                candidates: candidates(row.scope, row.options.map(option => option.node)), nearby,
            };
        });
        const existing = activeInteraction;
        const watch = state.watch;
        const opened = openScreen();
        return { state: 'diagnostic-ready', diagnostic: {
            panel: Boolean(panel), composer: Boolean(editor), header: Boolean(header), identified, nearEnd: nearEnd(),
            viewport: { width: innerWidth, height: innerHeight, hidden: document.hidden },
            rowCount: rows.length, incomingCount: rows.filter(row => row.incoming).length,
            selectedTarget: Boolean(request.id), targetFound: Boolean(targetRow), targetMatchesLatest: Boolean(targetRow && targetRow === recent.at(-1)),
            watch: watch ? { sameChat: sameChat(watch), expectedToken: watch.token === request.watch,
                following: watch.followEnd ?? null, baselineRows: watch.previous?.length ?? 0, pending: watch.candidates?.size ?? 0 } : null,
            tracked: existing ? { mode: existing.mode, sameChat: sameChat(existing), visible: visible(existing.root),
                targetMatches: Boolean(request.id && existing.rowId === request.id), opening: Boolean(existing.opening), pending: Boolean(existing.pending) } : null,
            openSurface: opened?.mode ?? null,
            surfaceControls: opened ? candidates(opened.root) : [],
            mainCandidates: !recent.length && panel ? candidates(panel).slice(-18) : [],
            dialogs: activeDialogs().slice(0, 12).map(root => ({ flow: root.matches(flowSurface) || root === flowDrawer,
                menu: isMenuScreen(root), frames: root.querySelectorAll('iframe').length,
                fields: root.querySelectorAll(formInputs).length })),
            inspect,
        } };
    }

    if (request.action === 'read') return identified ? current() : { state: 'unidentified-chat' };

    if (request.action === 'watch-check')
        return state.watch?.token === request.token && sameChat(state.watch) ? { state: 'ready' } : { state: 'chat-changed' };

    if (request.action === 'watch-start') {
        if (!identified) return { state: 'unidentified-chat' };
        state.watch = { ...target, token: request.token, previous: rows.map((row) => row.id), followEnd: nearEnd(), candidates: new Map() };
        return current();
    }
    if (request.action === 'watch-arm') {
        const watch = state.watch;
        if (watch?.token !== request.token || !sameChat(watch)) return { state: 'chat-changed' };
        const opened = request.includeLatest ? openScreen() : null;
        const chatHiddenByFlow = opened?.mode === 'flow' && !rows.length;
        if (!chatHiddenByFlow) watch.previous = rows.map((row) => row.id);
        watch.restoreBaseline = chatHiddenByFlow && !watch.previous.length;
        watch.followEnd = nearEnd();
        watch.candidates = new Map();
        const latest = rows.findLast((row) => row.incoming);
        if (request.includeLatest) {
            if (opened?.mode === 'flow') {
                const source = activeInteraction?.root === opened.root ? activeInteraction : opened;
                state.interaction = { ...target, ...opened, token: request.token, watch: request.token,
                    rowId: source.rowId ?? screenSource(opened)?.id, previousDialogs: new Set(activeDialogs()) };
                state.interaction.previousDialogs.delete(opened.root);
                watch.flowScreen = null;
            } else if (watch.followEnd && latest)
                watch.candidates.set(latest.id, { firstSeen: performance.now(), interactiveOnly: !request.includePlain });
        }
        if (key) Object.assign(watch, { key, anchor });
        return current();
    }
    if (request.action === 'watch-consume-flow') {
        const watch = state.watch, ui = state.interaction;
        if (watch?.token !== request.token || ui?.watch !== request.token || !sameChat(watch) || ui.mode !== 'flow' || !visible(ui.root))
            return { state: 'interaction-none' };
        if (interactionView(ui).interaction.signature === request.signature) watch.flowScreen = request.signature;
        return { state: 'ready' };
    }
    if (request.action === 'watch-poll') {
        const watch = state.watch;
        if (watch?.token !== request.token || !sameChat(watch)) return { state: 'chat-changed' };
        const ui = state.interaction;
        if (ui?.watch === request.token && ui.mode === 'flow' && ui.root && visible(ui.root)) {
            const surface = showInteraction(ui);
            if (surface.state === 'interaction-frame')
                return { ...current(), interaction: surface.interaction, flowFrame: surface.flowFrame, fresh: [] };
            const view = surface.interaction;
            const fresh = [];
            if (view.options.length && view.signature !== watch.flowScreen) {
                watch.flowScreen = view.signature;
                watch.flowSequence = (watch.flowSequence || 0) + 1;
                fresh.push({ id: `flow:${watch.flowSequence}`, text: view.title, options: view.options });
            }
            return { ...current(), fresh };
        }
        if (!nearEnd()) {
            watch.followEnd = false;
            return { state: 'history' };
        }
        if (watch.restoreBaseline) {
            if (rows.length) {
                watch.previous = rows.map(row => row.id);
                watch.restoreBaseline = false;
                watch.followEnd = true;
                if (key) Object.assign(watch, { key, anchor });
            }
            return { ...current(), fresh: [] };
        }
        if (rows.length === 0 && watch.previous.length > 0) return { ...current(), fresh: [] };
        const previous = new Set(watch.previous);
        const overlap = rows.findLastIndex((row) => previous.has(row.id));
        const rebase = !watch.followEnd || previous.size > 0 && overlap === -1;
        const fresh = [];
        const now = performance.now();
        if (rebase) watch.candidates.clear();
        else {
            for (const row of rows.slice(overlap + 1)) {
                if (row.incoming && !watch.candidates.has(row.id)) watch.candidates.set(row.id, { firstSeen: now });
            }
            const indexed = new Map(rows.map((row) => [row.id, row]));
            for (const [id, candidate] of watch.candidates) {
                const row = indexed.get(id);
                if (!row || now - candidate.firstSeen > 5000 && candidate.signature !== undefined) {
                    watch.candidates.delete(id);
                    continue;
                }
                if (!row.options.length && now - candidate.firstSeen < 350) {
                    if (candidate.interactiveOnly) continue;
                    break;
                }
                if (candidate.interactiveOnly && !row.options.length || !row.text && !row.options.length) {
                    if (now - candidate.firstSeen > 5000) watch.candidates.delete(id);
                    continue;
                }
                const signature = JSON.stringify([row.text, row.options.map(optionResult)]);
                if (signature !== candidate.signature) {
                    candidate.signature = signature;
                    fresh.push(incoming(row));
                }
            }
        }
        watch.previous = rows.map((row) => row.id);
        watch.followEnd = true;
        if (key) Object.assign(watch, { key, anchor });
        return { ...current(), fresh, rebase };
    }

    if (request.action === 'interaction-preview') {
        const tracked = activeInteraction?.root && visible(activeInteraction.root) && sameChat(activeInteraction) ? activeInteraction : null;
        const opened = tracked?.mode === 'menu' ? tracked : openScreen();
        const ui = opened?.root === tracked?.root ? tracked : opened || tracked;
        if (ui) {
            const result = showInteraction(ui);
            const source = screenSource(ui);
            const status = ui.mode === 'flow' && result.state === 'interaction-ready' &&
                !result.interaction.options.some(option => option.field) ? 'interaction-flow-no-fields' : result.state;
            return { ...result, state: status, latest: { id: source?.id ?? ui.rowId ?? tracked?.rowId ?? 'preview', text: ui.mode === 'flow' ? result.interaction.title :
                source?.text || result.interaction.title, options: result.interaction.options } };
        }
        return current();
    }

    if (request.action === 'interaction-block-test') {
        if (!identified) return { state: 'unidentified-chat' };
        const tracked = visible(activeInteraction?.root) && sameChat(activeInteraction) ? activeInteraction : null;
        const screen = tracked || openScreen();
        const row = screen ? screenSource(screen) : rows.findLast(item => item.incoming);
        const ui = { ...target, root: screen?.root, mode: screen?.mode || 'message', rowId: row?.id ?? screen?.rowId,
            token: request.token, watch: request.token, previousDialogs: new Set(activeDialogs().filter(root => root !== screen?.root)) };
        state.interaction = ui;
        state.watch = { ...target, token: request.token };
        const result = showInteraction(ui);
        return { ...result, title, latest: {
            id: ui.rowId ?? (screen ? ui.mode === 'flow' ? 'flow:block-test' : 'preview' : ''),
            text: row?.text ?? (screen ? result.interaction.title : ''), options: result.interaction.options,
        } };
    }

    if (request.action.startsWith('interaction-')) {
        const ui = state.interaction;
        if (request.action === 'interaction-read') {
            if (!identified) return { state: 'unidentified-chat' };
            const watch = request.watch ? state.watch : null;
            if (request.watch && (watch?.token !== request.watch || !sameChat(watch) || !nearEnd())) return { state: 'chat-changed' };
            if (ui && sameChat(ui) && ui.root && visible(ui.root)) {
                if (!watch || ui.watch === request.watch && (!request.id || ui.rowId === request.id)) return showInteraction(ui);
                if (ui.mode === 'menu' && ui.rowId && ui.rowId === request.id && ui.adoptable !== false && !ui.opening && !ui.pending) {
                    Object.assign(ui, target, { token: request.token, watch: request.watch });
                    return showInteraction(ui);
                }
                return { state: 'interaction-unconfirmed' };
            }
            const screen = openScreen();
            const source = screen && screenSource(screen, true);
            if (screen && (!watch || screen.mode === 'menu' && source?.id === request.id && request.id)) {
                state.interaction = { ...target, ...screen, token: request.token, watch: request.watch,
                    rowId: source?.id ?? screenSource(screen)?.id, adoptable: Boolean(source), previousDialogs: new Set() };
                return showInteraction(state.interaction);
            }
            if (watch && screen?.mode === 'menu') return { state: 'interaction-unconfirmed' };
            const row = request.id ? rows.find((item) => item.id === request.id && item.incoming) :
                rows.findLast((item) => item.incoming);
            if (!row) return { state: 'interaction-none' };
            const next = { ...target, token: request.token, watch: request.watch, rowId: row.id, mode: 'message' };
            state.interaction = next;
            return showInteraction(next);
        }
        if (request.action === 'interaction-flow') {
            if (!ui || ui.watch !== request.watch || !sameChat(ui) || ui.mode !== 'flow' || !visible(ui.root))
                return { state: 'interaction-none' };
            return showInteraction(ui);
        }
        if (!ui || ui.token !== request.token || !sameChat(ui)) return { state: 'chat-changed' };

        if (request.action === 'interaction-snapshot')
            return ui.mode === 'message' || visible(ui.root) ? showInteraction(ui) : { state: 'interaction-none' };

        if (request.action === 'interaction-frame-target') {
            if (ui.mode !== 'flow') return { state: 'interaction-none' };
            if (!visible(ui.root)) ui.root = screenFrom(ui);
            if (!ui.root) return { state: 'interaction-complete' };
            return showInteraction(ui);
        }

        if (request.action === 'interaction-dismiss') {
            if (ui.mode !== 'menu' && ui.mode !== 'flow') return { state: 'interaction-none' };
            if (!visible(ui.root)) {
                delete state.interaction;
                return { state: 'interaction-complete' };
            }
            if (!ui.dismissed) {
                const close = [...ui.root.querySelectorAll('button, [role="button"], [data-tab]')].find((node) =>
                    enabled(node) && menuCloseControl(node));
                ui.dismissed = true;
                if (close) close.click();
                else return { state: 'interaction-escape' };
            }
            return { state: 'interaction-dispatched' };
        }

        if (request.action === 'interaction-status') {
            if (ui.opening) {
                ui.root = screenFrom(ui);
                if (!ui.root) return { state: 'interaction-opening' };
                const signature = interactionView(ui).interaction.signature;
                const now = performance.now();
                if (signature !== ui.openSignature) {
                    ui.openSignature = signature;
                    ui.openStableAt = now;
                }
                if (now - ui.openStableAt < 150 && now - ui.openedAt < 1650) return { state: 'interaction-opening' };
                ui.opening = false;
                return showInteraction(ui);
            }
            const pending = ui.pending;
            if (!pending) return showInteraction(ui);
            const echoLabel = pending.kind === 'confirm' ? ui.menuSelection || pending.label : pending.label;
            const echo = rows.some((row) => !row.incoming && !pending.outgoing.has(row.id) && row.text === echoLabel);
            if (ui.mode === 'message' && ui.previousDialogs) {
                const menu = menuRoots().find((root) => !ui.previousDialogs.has(root) && isMenuScreen(root) &&
                    listOptions(root).some(item => item.kind === 'option'));
                if (menu) {
                    Object.assign(ui, { mode: 'menu', root: menu, pending: null });
                    return showInteraction(ui);
                }
                const form = activeDialogs().find(root => !ui.previousDialogs.has(root) && (root === flowDrawer || root.matches(flowSurface)));
                if (form) {
                    Object.assign(ui, { mode: 'flow', root: form, pending: null });
                    return showInteraction(ui);
                }
            }
            if (ui.root && !visible(ui.root)) {
                const nextRoot = screenFrom(ui);
                if (nextRoot) ui.root = nextRoot;
                else {
                    pending.closedAt ??= performance.now();
                    if (!echo && performance.now() - pending.closedAt < 250)
                        return { state: 'interaction-dispatched' };
                    delete state.interaction;
                    return { state: 'interaction-complete' };
                }
            }
            if (echo) {
                delete state.interaction;
                return { state: 'interaction-complete' };
            }
            if (ui.root) {
                let view = interactionView(ui);
                if (ui.mode === 'menu' && pending.kind === 'option' && !view.items.some(item => item.kind === 'confirm')) {
                    const container = menuRoots().find(root => root !== ui.root && root.contains(ui.root) &&
                        listOptions(root).some(item => item.kind === 'confirm'));
                    if (container) {
                        ui.root = container;
                        view = interactionView(ui);
                    }
                }
                const selected = view.items.find(item => item.kind === pending.kind && item.label === pending.label &&
                    item.field === pending.field && item.fieldValue === pending.fieldValue);
                const selectedState = selected ? pickedState(selected.node) : null;
                const otherSelected = ui.mode === 'menu' && pending.kind === 'option' &&
                    view.items.some(item => item.kind === 'option' && item !== selected && pickedState(item.node) === true);
                if (ui.mode === 'menu' && pending.kind === 'option' && view.items.some((item) => item.kind === 'confirm') &&
                    !otherSelected && (selectedState === true || !pending.confirmBefore)) {
                    ui.pending = null;
                    ui.menuSelection = pending.label;
                    return { state: 'interaction-confirm', interaction: view.interaction };
                }
                if (ui.mode === 'menu' && ['option', 'confirm'].includes(pending.kind)) return { state: 'interaction-dispatched' };
                if (ui.mode === 'flow' && pending.choiceTarget !== null) {
                    if (selectedState !== pending.choiceTarget) return { state: 'interaction-dispatched' };
                    ui.pending = null;
                    if (ui.watch && state.watch?.token === ui.watch) state.watch.flowScreen = null;
                    return { state: 'interaction-filled', interaction: view.interaction };
                }
                if (view.interaction.signature !== pending.signature) {
                    ui.pending = null;
                    return { state: 'interaction-ready', interaction: view.interaction };
                }
            }
            return { state: 'interaction-dispatched' };
        }
        if (request.action !== 'interaction-pick' || ui.root && !visible(ui.root)) return { state: 'interaction-none' };
        const view = interactionView(ui);
        const option = view.interaction.options.find((item) => item.id === request.option?.id &&
            item.kind === request.option.kind && item.label === request.option.label);
        const control = option && view.items[Number(option.id)];
        if (!control) return { state: 'interaction-option-missing' };
        if (control.kind === 'field') {
            const changed = control.node.value !== request.value;
            if (!setField(control, request.value)) return { state: 'interaction-field-error' };
            if (changed && ui.watch && state.watch?.token === ui.watch) state.watch.flowScreen = null;
            return showInteraction(ui, 'interaction-filled');
        }
        if (control.option) {
            const changed = control.node.value !== control.option.value;
            selectFieldChoice(control);
            if (changed && ui.watch && state.watch?.token === ui.watch) state.watch.flowScreen = null;
            return showInteraction(ui, 'interaction-filled');
        }
        const desired = ui.mode === 'flow' ? choiceTarget(control, request.value) : null;
        if (desired !== null && pickedState(control.node) === desired)
            return showInteraction(ui, 'interaction-filled');
        if (control.kind === 'menu' || control.kind === 'flow' || request.asMenu && control.kind === 'button') {
            ui.mode = control.kind === 'flow' ? 'flow' : 'menu';
            ui.previousDialogs = new Set(ui.mode === 'menu' ? menuRoots() : activeDialogs());
            ui.opening = true;
            ui.menuSelection = null;
            ui.openedAt = performance.now();
            ui.openSignature = null;
            control.node.click();
            return { state: 'interaction-opening' };
        }
        let pointer = null;
        if (request.pointerConfirmation && ui.mode === 'menu' && control.kind === 'confirm' &&
            control.node.ownerDocument === document) {
            if (ui.menuSelection && view.items.some(item => item.kind === 'option' &&
                item.label !== ui.menuSelection && pickedState(item.node) === true))
                return { state: 'interaction-menu-selection-changed' };
            control.node.scrollIntoView({ block: 'nearest', inline: 'nearest', behavior: 'instant' });
            pointer = hitPoint(control.node);
            const rect = control.node.getBoundingClientRect();
            const outside = rect.right <= 0 || rect.left >= innerWidth || rect.bottom <= 0 || rect.top >= innerHeight;
            if (!pointer && !outside) return { state: 'interaction-menu-confirm-obscured' };
        }
        if (ui.mode === 'message') ui.previousDialogs = new Set(menuRoots());
        ui.pending = { kind: control.kind, label: control.label, signature: view.interaction.signature,
            confirmBefore: view.items.some((item) => item.kind === 'confirm'), choiceTarget: desired,
            field: control.field, fieldValue: control.fieldValue,
            outgoing: new Set(rows.filter((row) => !row.incoming).map((row) => row.id)) };
        if (pointer) return { state: 'click-target', ...pointer };
        control.node.click();
        return { state: 'interaction-dispatched' };
    }

    if (request.action.startsWith('print-')) {
        const ordered = () => [...rows].sort((a, b) => a.element.getBoundingClientRect().top - b.element.getBoundingClientRect().top);
        if (request.action === 'print-messages') {
            const available = ordered().slice(-200);
            if (!available.length) return { state: 'no-messages' };
            state.printSelection = { ...target, token: request.token, ids: available.map((row) => row.id) };
            const messages = available.map((row) => ({
                id: row.id, incoming: row.incoming, text: row.text.slice(0, 140), label: row.label.slice(0, 240),
            }));
            return { state: 'ready', title, messages };
        }

        const selection = state.printSelection;
        if (selection?.token !== request.token || !sameChat(selection)) return { state: 'chat-changed' };
        const topOf = (row) => row.element.getBoundingClientRect().top;
        const bottomOf = (row) => row.element.getBoundingClientRect().bottom;
        const find = (id) => rows.find((row) => row.id === id);
        const viewport = (scroller) => {
            const bounds = panel.getBoundingClientRect();
            const top = Math.max(0, bounds.top, header?.getBoundingClientRect().bottom ?? 0);
            const bottom = Math.min(window.innerHeight, bounds.bottom, footer === panel ? bounds.bottom : footer.getBoundingClientRect().top);
            const scrollRect = scroller?.getBoundingClientRect();
            const x = Math.max(0, bounds.left, scrollRect ? scrollRect.left + scroller.clientLeft : 0);
            const y = Math.max(top, scrollRect ? scrollRect.top + scroller.clientTop : 0);
            const maxX = Math.min(window.innerWidth, bounds.right, scrollRect ? scrollRect.left + scroller.clientLeft + scroller.clientWidth : Infinity);
            const maxY = Math.min(bottom, scrollRect ? scrollRect.top + scroller.clientTop + scroller.clientHeight : Infinity);
            return { x, y, width: maxX - x, height: maxY - y, viewWidth: window.innerWidth, viewHeight: window.innerHeight, scroll: scroller?.scrollTop ?? 0 };
        };
        const captureFrame = (capture) => {
            const frame = viewport(capture.scroller);
            const scroller = capture.scroller;
            const reverse = scroller && (frame.scroll < 0 || getComputedStyle(scroller).flexDirection === 'column-reverse');
            const scrollEnd = !scroller || reverse ? 0 : Math.max(0, scroller.scrollHeight - scroller.clientHeight);
            const remaining = Math.max(0, scrollEnd - frame.scroll);
            const atEnd = remaining <= 1;
            const last = atEnd && ordered().findLast(row => (!scroller || scroller.contains(row.element)) &&
                topOf(row) < frame.y + frame.height && bottomOf(row) > frame.y);
            const end = last ? Math.min(bottomOf(last) - frame.y, frame.height) + frame.scroll :
                frame.scroll + frame.height + remaining;
            return { ...frame, start: capture.start, end, atEnd };
        };

        if (request.action === 'print-start') {
            const firstRow = selection.ids.includes(request.firstId) ? find(request.firstId) : null;
            if (!firstRow) return { state: 'print-range-changed' };
            const lastRow = ordered().at(-1);
            let scroller = null;
            for (let node = firstRow.element.parentElement; node && panel.contains(node); node = node.parentElement) {
                if (node.contains(lastRow.element) && /auto|scroll|overlay/.test(getComputedStyle(node).overflowY)) {
                    scroller = node;
                    if (node.scrollHeight - node.clientHeight > 2) break;
                }
            }
            const frame = viewport(scroller);
            if (frame.width <= 0 || frame.height <= 0) return { state: 'print-viewport' };
            const start = topOf(firstRow) - frame.y + frame.scroll;
            selection.capture = { firstId: firstRow.id, scroller, originalScroll: frame.scroll, start };
            return { state: 'ready', frame: captureFrame(selection.capture) };
        }

        const capture = selection.capture;
        if (!capture) return { state: 'print-range-changed' };
        if (request.action === 'print-restore') {
            if (capture.scroller?.isConnected) capture.scroller.scrollTo({ top: capture.originalScroll, behavior: 'instant' });
            delete state.printSelection;
            return { state: 'ready' };
        }
        if (capture.scroller && (!capture.scroller.isConnected || !panel.contains(capture.scroller)))
            return { state: 'print-range-changed' };
        if (request.action === 'print-move') {
            if (!capture.scroller || !Number.isFinite(request.scroll)) return { state: 'print-viewport' };
            capture.scroller.scrollTo({ top: request.scroll, behavior: 'instant' });
            return { state: 'ready' };
        }
        if (request.action === 'print-frame') {
            const frame = captureFrame(capture);
            const referenceStart = find(capture.firstId);
            if (referenceStart && Math.abs(topOf(referenceStart) - frame.y + frame.scroll - capture.start) > 2)
                return { state: 'print-range-changed' };
            return { state: 'ready', frame };
        }
        return { state: 'failed' };
    }

    if (request.action === 'stage' || request.action === 'begin-send') {
        if (request.watch) {
            if (state.watch?.token !== request.watch || !sameChat(state.watch)) return { state: 'chat-changed' };
            if (!nearEnd()) return { state: 'history' };
        } else if (!identified) return { state: 'unidentified-chat' };
        if (request.id && !rows.some((row) => row.id === request.id && row.incoming))
            return { state: 'chat-changed' };
        if (typeof request.reply !== 'string' || !clean(request.reply) || request.reply.length > 4096) return { state: 'failed' };
        const reply = clean(request.reply);
        const draft = displayed();
        const reuse = request.action === 'begin-send' && request.allowMatchingDraft && draft === reply;
        if ((draft && !reuse) || editor.querySelector('img, [contenteditable="false"]')) return { state: 'draft' };
        if (!focusEditor()) return { state: 'focus-failed' };
        if (request.action === 'stage') {
            document.execCommand('insertText', false, request.reply.replace(/\r\n?/g, '\n'));
            return { state: displayed() === reply ? 'prepared' : 'insert-failed', title };
        }
        state.pending = {
            ...target, token: request.token, reply, insertionText: request.reply.replace(/\r\n?/g, '\n'),
            outgoing: new Set(rows.filter((row) => !row.incoming).map((row) => row.id)), dispatched: false,
        };
        if (reuse) {
            const selection = window.getSelection();
            if (!selection) return { state: 'prepared', title };
            const range = document.createRange();
            range.selectNodeContents(editor);
            selection.removeAllRanges();
            selection.addRange(range);
        }
        return { state: 'insert-target', title };
    }

    const pending = state.pending;
    if (!pending || pending.token !== request.token || !sameChat(pending)) return { state: 'chat-changed' };
    const input = displayed();
    if (request.action === 'input-status' || request.action === 'insert-fallback') {
        if (input === pending.reply) return { state: 'prepared' };
        if (input) return { state: 'draft-changed' };
        if (request.action === 'input-status') return { state: 'empty' };
        if (!focusEditor()) return { state: 'focus-failed' };
        document.execCommand('insertText', false, pending.insertionText);
        return { state: 'check-input' };
    }

    const readSendStatus = () => {
        const sent = rows.some((row) => !row.incoming && !pending.outgoing.has(row.id) && row.text === pending.reply);
        if (sent) {
            delete state.pending;
            return { state: 'sent', title };
        }
        if (!input && pending.dispatched) return { state: 'cleared' };
        return { state: input === pending.reply ? 'pending' : 'draft-changed' };
    };
    if (request.action === 'send-status') return readSendStatus();
    if (!['submit', 'send-target'].includes(request.action)) return { state: 'failed' };
    const status = readSendStatus();
    if (status.state !== 'pending') return status;
    if (request.action === 'submit') {
        const button = sendButton();
        if (!button) return { state: 'send-unavailable' };
        pending.dispatched = true;
        button.click();
        return { state: 'dispatched' };
    }
    if (!request.forceEnter) {
        const button = sendButton();
        if (button) {
            const pointer = hitPoint(button);
            if (pointer) {
                pending.dispatched = true;
                return { state: 'click-target', ...pointer };
            }
        }
    }

    if (!focusEditor()) return { state: 'focus-failed' };
    pending.dispatched = true;
    return { state: 'enter-target' };
})
