(function (request) {
    'use strict';
    if (location.origin !== 'https://web.whatsapp.com') return { state: 'outside' };
    const stateSlot = Symbol.for('WhatsBrowser.bridge');
    const state = window[stateSlot] ??= {};
    const visible = (node) => node?.getClientRects().length > 0;
    const first = (root, selectors) => {
        for (const selector of selectors) {
            const node = [...(root?.querySelectorAll(selector) ?? [])].find(visible);
            if (node) return node;
        }
        return null;
    };
    const dialogSelectors = '[role="dialog"], [aria-modal="true"], [role="listbox"], [role="menu"], ' +
        '[data-testid*="flow-dialog"], [data-testid*="flow-screen"], [data-testid*="list-message-options"], ' +
        '[data-testid*="list-message-modal"], [data-testid*="list-picker"], [data-testid*="single-select-modal"]';
    const activeDialogs = () => [...document.querySelectorAll(dialogSelectors)].filter(visible);
    const activeInteraction = state.interaction;
    const formOverlay = activeInteraction?.mode === 'flow' && activeInteraction.panel?.isConnected &&
        (request.action.startsWith('interaction-') || request.action === 'watch-poll' || request.action === 'watch-consume-flow') &&
        (visible(activeInteraction.root) || activeDialogs().some((root) => !activeInteraction.previousDialogs?.has(root)));
    const main = first(document, ['#main', '[data-testid="conversation-panel-wrapper"]', '[data-testid="conversation-panel"]']) ||
        (formOverlay ? activeInteraction.panel : null);
    const editable = '[contenteditable="true"]';
    const editor = first(main || document, [
        `footer ${editable}[data-tab="10"]`,
        `[data-testid="conversation-compose-box-input"]${editable}`,
        `[data-testid="conversation-compose-box-input"] ${editable}`,
        `footer ${editable}[role="textbox"]`,
        `[data-testid="conversation-compose-box"] ${editable}`,
        `footer ${editable}`,
        ...(main ? [`${editable}[data-lexical-editor="true"][role="textbox"]`] : []),
    ]) || (formOverlay && main === activeInteraction.panel ? main.querySelector(`footer ${editable}`) : null);
    const panel = main || editor?.closest('main, [role="main"]') || editor?.closest('footer')?.parentElement;
    if (!panel || !editor) return { state: 'no-chat' };
    const composer = editor.closest('[data-testid="conversation-compose-box"]');
    const footer = editor.closest('footer') || composer || panel;
    const header = first(panel, ['header', '[data-testid="conversation-panel-header"]']) || (formOverlay ? panel.querySelector('header') : null);
    const titleNode = first(header, ['[data-testid="conversation-info-header-chat-title"]', 'span[title]', 'span[dir="auto"]']) ||
        (formOverlay ? header?.querySelector('[data-testid="conversation-info-header-chat-title"], span[title], span[dir="auto"]') : null);
    const title = (titleNode?.getAttribute('title') || titleNode?.textContent || '').trim().slice(0, 120);
    const selectedChat = document.querySelector('#pane-side [aria-selected="true"], #pane-side [aria-current="true"]');
    const selectedKey = selectedChat?.getAttribute('data-id') || '';
    const directionSelector = '.message-in, .message-out';
    const nativeSelector = '[data-id^="false_"], [data-id^="true_"], [data-message-id]';
    const clean = (text) => (text || '').replace(/\r\n?/g, '\n').replace(/[\u200B\u2060\uFEFF]/g, '').replace(/\u00a0/g, ' ').trim();
    const messageContainer = '[data-testid="msg-container"], [data-testid="message-container"]';
    const messageChrome = 'blockquote, [aria-hidden="true"], [data-testid*="quoted" i], [data-testid*="quote-message" i], ' +
        '[data-testid*="msg-meta" i], [data-testid*="msg-time" i], [data-testid*="message-time" i], ' +
        '[data-testid*="msg-menu" i], [data-testid*="url-preview" i], [data-testid*="reaction" i]';
    const excluded = `a[href], ${messageChrome}`;
    const labelOf = (node) => clean(node.innerText || node.getAttribute('aria-label') || node.getAttribute('title') || node.textContent).slice(0, 250);
    const enabled = (node) => visible(node) && !node.disabled && node.getAttribute('aria-disabled') !== 'true';
    const controls = 'button, [role="button"], [role="option"], [role="radio"], [role="checkbox"], [role="menuitem"], [role="menuitemradio"]';
    const menuMarker = '[data-testid*="list-button" i], [data-testid*="list-cta" i], [data-testid*="list-msg-cta" i], ' +
        '[data-testid*="list-message-button" i], [data-testid*="list-msg-button" i], [data-testid*="list-message-cta" i], ' +
        '[data-testid*="single-select-button" i], [data-testid*="singleselectbutton" i], [data-button-type="list" i], ' +
        '[data-button-type="single_select" i], [data-action-type="single_select" i]';
    const actionMarker = `${menuMarker}, [data-testid*="quick-reply" i], [data-testid*="reply-button" i], ` +
        '[data-testid*="flow-button" i], [data-testid*="interactive-button" i]';
    const semanticButton = 'button, [role="button"], [tabindex="0"], [aria-haspopup], [aria-controls]';
    const clickable = `${semanticButton}, ${actionMarker}`;
    const iconSelector = '[data-icon], [data-testid*="icon" i]';
    const menuCaption = /^(?:(?:ver|abrir|mostrar) (?:a |o |as )?(?:lista|menu|opções)|(?:escolha|escolher|selecionar|selecione) (?:uma )?opção|(?:view|open|show) (?:the )?(?:list|menu|options)|choose an option)$/i;
    const menuIcon = /list|single[-_ ]?select/i;
    const menuRows = '[data-testid*="list-message-row"], [data-testid*="list-row"], [data-testid*="list-message-item"], ' +
        '[role="option"], [role="radio"], [role="menuitem"], [role="menuitemradio"], input[type="radio"]';
    const captionNodes = (scope) => [...scope.querySelectorAll('span, div')].filter((node) => node.textContent.length < 50 && menuCaption.test(clean(node.textContent)));

    function content(scope, options) {
        const blocked = (node) => options.some((item) => item.node.contains(node)) ||
            node.matches(messageChrome) || node.matches('button, [role="button"], input, video, audio, svg, script, style');
        const body = first(scope, [
            '[data-testid*="interactive" i][data-testid*="body" i]',
            '[data-testid*="list-message-body" i], [data-testid*="template-body" i], [data-testid*="button-message-body" i]',
            '[data-testid="message-body"], [data-testid="msg-body"], [data-testid="msg-text"]',
        ]);
        const ordinary = [...scope.querySelectorAll('[data-testid="selectable-text"], span.selectable-text, .copyable-text[dir="auto"]')]
            .filter((node) => visible(node) && !node.closest(messageChrome) && !node.closest('button, [role="button"]') &&
                !options.some((item) => item.node.contains(node)));
        const text = body && !blocked(body) && !body.closest(messageChrome) && !body.closest('button, [role="button"]') ? body :
            !options.length ? ordinary.at(-1) : null;
        if (text && !text.querySelector(messageChrome) && !options.some((item) => text.contains(item.node))) {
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
            [...wrapper.querySelectorAll(directionSelector)].every((node) => node === direction || scope.contains(node));
        const wrapper = scope.closest(messageContainer);
        if (wrapper && singleMessage(wrapper)) scope = wrapper;
        else if (scope.parentElement && scope.parentElement !== panel && scope.parentElement.childElementCount <= 8) {
            const siblingActions = [...scope.parentElement.children].some((node) => node !== scope &&
                !node.closest(excluded) && (node.matches(clickable) || node.querySelector(clickable) ||
                    captionNodes(node).length || menuCaption.test(clean(node.textContent))));
            if (siblingActions && singleMessage(scope.parentElement)) scope = scope.parentElement;
        }
        const row = [direction, scope, element].find(visible) || [...scope.children].find(visible);
        return { id, key: parts?.[2] || '', row, scope, incoming };
    }

    function readRows() {
        const rows = new Map();
        const fallbackCounts = new Map();
        const elements = new Set();
        function remember({ id, key, row, scope, incoming }, options, text) {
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
            rows.set(rowId, { id: rowId, key, incoming, element: row, label, text, options: incoming ? options : [] });
        }
        for (const element of panel.querySelectorAll(`${directionSelector}, ${nativeSelector}, ${messageContainer}`)) {
            if (footer !== panel && footer.contains(element)) continue;
            const message = identify(element);
            if (!message.row || message.incoming === null || elements.has(message.scope) || message.id && rows.has(message.id)) continue;
            const options = messageOptions(message.scope);
            remember(message, options, content(message.scope, options));
        }
        for (const caption of captionNodes(panel)) {
            if (!visible(caption) || caption.closest(`${excluded}, header, footer, ${dialogSelectors}`) ||
                [...elements].some((scope) => scope.contains(caption))) continue;
            const card = unmarkedMenu(caption);
            if (card && !elements.has(card.scope)) remember(card, card.options, card.text);
        }
        return [...rows.values()].sort((a, b) =>
            a.element === b.element ? 0 : a.element.compareDocumentPosition(b.element) & Node.DOCUMENT_POSITION_FOLLOWING ? -1 : 1);
    }

    function unmarkedMenu(caption) {
        const surface = panel.getBoundingClientRect();
        for (let scope = caption.parentElement, depth = 0; scope && scope !== panel && depth < 7; scope = scope.parentElement, depth++) {
            if (scope.querySelector('header, footer, [role="log"], [role="grid"], [role="listbox"]') ||
                scope.querySelectorAll(`${nativeSelector}, ${directionSelector}, ${messageContainer}`).length > 3) break;
            const body = [...scope.querySelectorAll('[data-pre-plain-text], [data-testid*="message-body" i], strong, b'), ...scope.children]
                .find((node) => !node.contains(caption) && !node.closest(messageChrome) && visible(node) &&
                    clean(node.textContent).length >= 12);
            if (!body) continue;
            const options = messageOptions(scope);
            const trigger = options.find((item) => item.kind === 'menu' && item.node.contains(caption));
            if (!trigger || trigger.node.contains(body)) continue;
            const aligned = trigger.node.getBoundingClientRect();
            const bodyBounds = body.getBoundingClientRect();
            const gap = aligned.top - bodyBounds.bottom;
            if (gap < -4 || gap > 48 || bodyBounds.right <= aligned.left || bodyBounds.left >= aligned.right) continue;
            const text = content(scope, options);
            if (!text || menuCaption.test(text)) continue;
            const onIncomingSide = surface.right - aligned.right - (aligned.left - surface.left) > 24;
            const message = identify(scope);
            if (message.incoming === false || message.incoming === null && !onIncomingSide) return null;
            return { ...message, scope, row: visible(scope) ? scope : trigger.node, incoming: true, text, options };
        }
        return null;
    }

    const rows = readRows();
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

    function messageOptions(scope) {
        const options = [];
        const captions = new Set(captionNodes(scope));
        const candidates = new Set([...scope.querySelectorAll(`${clickable}, ${iconSelector}`), ...captions]);
        for (const candidate of candidates) {
            let ancestor = candidate.closest(clickable);
            const listIcon = candidate.matches(iconSelector) && menuIcon.test(`${candidate.getAttribute('data-icon')} ${candidate.getAttribute('data-testid')}`);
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
            if (!node || node === scope || !scope.contains(node) || !enabled(node) || node.closest(excluded) || node.matches('[role="link"]') ||
                options.some((item) => item.node.contains(node) || node.contains(item.node))) continue;
            const label = labelOf(node);
            const testId = `${node.getAttribute('data-testid') || ''} ${node.closest(actionMarker)?.getAttribute('data-testid') || ''}`;
            const icons = [node, ...node.querySelectorAll(iconSelector)].flatMap((icon) =>
                [icon.getAttribute('data-icon'), icon.getAttribute('data-testid')]).filter(Boolean).join(' ');
            const markers = `${testId} ${node.className || ''} ${icons}`;
            if (!label || /msg-menu|context-menu|down-context|reaction|forward|retry|download|play|pause|call|open-link|external-link|cta[-_]?url|location|payment|catalog/i.test(markers) ||
                /^(?:menu (?:d[ae] )?mensagem|mais opções|more options|message menu|encaminhar|forward|reagir|react|baixar|download|ligar|call|abrir link|open link)$/i.test(label)) continue;
            const popup = node.getAttribute('aria-haspopup');
            const controlled = document.getElementById(node.getAttribute('aria-controls') || '');
            const kind = /(?:^|[\s_-])(?:flows?|form)(?:[\s_-]|$)/i.test(markers) ||
                /^(?:abrir formulário|open form|open flow|ver resposta|view response)$/i.test(label) ? 'flow' :
                node.matches(menuMarker) || node.closest(menuMarker) ||
                /(?:^|[\s_-])(?:list|listmessage|singleselect)(?:[\s_-]|$)|single[-_ ]select|message[-_ ]menu[-_ ]button|menu[-_ ](?:list|options|button)/i.test(markers) ||
                /^(?:listbox|menu|true|dialog)$/.test(popup) || controlled && isMenuScreen(controlled) ||
                menuCaption.test(label)
                    ? 'menu' : 'button';
            if (kind === 'button' && !node.matches('button, [role="button"], [data-testid*="quick-reply" i], [data-testid*="reply-button" i], [data-testid*="interactive-button" i]'))
                continue;
            options.push({ node, kind, ...optionDetails(node) });
        }
        return options.slice(0, 24);
    }

    function isMenuScreen(root) {
        return root.matches('[role="listbox"], [role="menu"], [data-testid*="list-message-"], [data-testid*="list-picker"], [data-testid*="single-select-modal"]') ||
            Boolean(root.querySelector(menuRows));
    }

    function fieldLabel(node) {
        const reference = node.getAttribute('aria-labelledby');
        return clean(node.getAttribute('aria-label') || (reference && document.getElementById(reference.split(' ')[0])?.textContent) ||
            [...(node.labels || [])].map(labelOf).filter(Boolean).join(' ') || node.placeholder || node.name).slice(0, 250);
    }

    function optionDetails(node, menuItem = false) {
        const description = node.querySelector('[data-testid*="description" i], [data-testid*="subtitle" i], [data-testid*="secondary" i]');
        const referenced = node.getAttribute('aria-describedby')?.split(/\s+/).map(id => document.getElementById(id))
            .filter(Boolean).map(labelOf).filter(Boolean).join(' ');
        let detail = description && labelOf(description) || referenced;
        const title = node.querySelector('[data-testid*="row-title" i], [data-testid*="list-title" i], [data-testid*="option-title" i]');
        const fullLabel = labelOf(node);
        let label = title ? labelOf(title) : detail && fullLabel.endsWith(detail) ? fullLabel.slice(0, -detail.length).trim() : fullLabel;
        if (menuItem && !detail && !title && fullLabel.includes('\n')) {
            const [first, ...rest] = fullLabel.split('\n');
            label = clean(first);
            detail = clean(rest.join('\n'));
        }
        return { label, description: detail || undefined };
    }

    function screenOptions(root, mode) {
        const list = [];
        const knownMenuItems = menuRows;
        for (const node of root.querySelectorAll(`${controls}, ${knownMenuItems}, input, textarea, select`)) {
            if (!enabled(node) || node.closest(excluded) || list.some((item) => item.node === node || item.node.contains(node))) continue;
            const tag = node.tagName;
            if (mode === 'flow' && tag === 'SELECT') {
                for (const option of node.options) {
                    if (!option.disabled && option.value !== '') list.push({ node, kind: 'choice', label: clean(option.label), option,
                        field: fieldLabel(node), fieldType: 'select', fieldValue: option.value });
                }
                continue;
            }
            const standardField = tag === 'TEXTAREA' || tag === 'INPUT' && ['text', 'email', 'tel', 'number', 'date', 'time', 'url', 'search'].includes(node.type);
            if (standardField && mode === 'flow' && !node.readOnly) {
                const label = fieldLabel(node);
                if (label) list.push({ node, kind: 'field', label, field: label, fieldType: tag === 'TEXTAREA' ? 'textarea' : node.type });
                continue;
            }
            const details = node.matches('input') ? { label: fieldLabel(node) } : optionDetails(node, mode === 'menu' && node.matches(knownMenuItems));
            const { label } = details;
            if (!label || /^(?:fechar|close|cancelar|cancel|voltar|back|×)$/i.test(label)) continue;
            if (mode === 'menu') {
                if (/^(?:enviar(?: resposta| seleção)?|send(?: reply| selection)?|confirmar|confirm|selecionar|select)$/i.test(label) && !node.matches(knownMenuItems))
                    list.push({ node, kind: 'confirm', label });
                else if (node.matches(knownMenuItems) || node.matches(controls))
                    list.push({ node, kind: 'option', ...details });
            } else if (node.matches(controls) || node.matches('input[type="radio"], input[type="checkbox"]')) {
                const type = node.matches('input[type="radio"], [role="radio"]') ? 'radio' :
                    node.matches('input[type="checkbox"], [role="checkbox"]') ? 'checkbox' : null;
                const group = node.closest('fieldset, [role="radiogroup"], [role="group"]');
                const legend = group?.querySelector('legend');
                const field = type === 'radio' ? legend && labelOf(legend) || group && fieldLabel(group) || node.name || label : label;
                list.push({ node, kind: 'control', ...details, field: type ? field : undefined,
                    fieldType: type || undefined, fieldValue: node.value === 'on' ? undefined : node.value });
            }
        }
        return list.filter((item) => item.label).slice(0, 100);
    }

    function interactionView(ui) {
        const row = rows.find((item) => item.id === ui.rowId);
        const items = ui.root ? screenOptions(ui.root, ui.mode) : row?.options ?? [];
        const titleNode = ui.root?.querySelector('h1, h2, h3, [role="heading"], [data-testid*="screen-title"]');
        const name = ui.root ? clean(titleNode?.innerText || ui.root.getAttribute('aria-label')) || (ui.mode === 'flow' ? 'WhatsApp Flow' : 'Menu do WhatsApp') :
            title || 'Conversa aberta';
        const options = items.map((item, index) => optionResult(item, index));
        const signature = JSON.stringify([ui.mode, name, options]);
        return { items, interaction: { token: ui.token, kind: ui.mode, title: name, options, signature, text: ui.root ? '' : row?.text ?? '' } };
    }

    function showInteraction(ui, status = 'interaction-ready') {
        const view = interactionView(ui).interaction;
        if (ui.mode === 'flow' && !view.options.length && ui.root?.querySelector('iframe'))
            return { state: 'interaction-frame' };
        if (ui.mode === 'message' && !view.options.length)
            return { state: 'interaction-no-options', interaction: view };
        return { state: status, interaction: view };
    }

    function screenFrom(ui) {
        return activeDialogs().filter((root) => !ui.previousDialogs.has(root))
            .find((root) => screenOptions(root, ui.mode).length || root.querySelector('iframe'));
    }

    function pickedState(node) {
        if (node.matches('input[type="radio"], input[type="checkbox"]')) return node.checked;
        const aria = node.getAttribute('aria-checked') ?? node.getAttribute('aria-selected') ?? node.getAttribute('aria-pressed');
        return aria === null ? null : aria === 'true';
    }

    function setField(control, value) {
        const node = control.node;
        const prototype = node.tagName === 'TEXTAREA' ? HTMLTextAreaElement.prototype : HTMLInputElement.prototype;
        const setter = Object.getOwnPropertyDescriptor(prototype, 'value')?.set;
        if (!setter || typeof value !== 'string' || value.length > 4096 || node.maxLength >= 0 && value.length > node.maxLength) return false;
        node.focus();
        setter.call(node, value);
        if (node.value !== value) return false;
        node.dispatchEvent(new Event('input', { bubbles: true }));
        node.dispatchEvent(new Event('change', { bubbles: true }));
        return true;
    }

    const optionResult = ({ kind, label, description, field, fieldType, fieldValue }, index) =>
        ({ id: String(index), kind, label, description, field, fieldType, fieldValue });
    const incoming = (row) => row ? {
        id: row.id, text: row.text.slice(0, 8192),
        options: row.options.map(optionResult),
    } : null;
    const current = () => ({ state: 'ready', title, latest: incoming(rows.findLast((row) => row.incoming)) });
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

    if (request.action === 'read') return identified ? current() : { state: 'unidentified-chat' };

    if (request.action === 'watch-start') {
        if (!identified) return { state: 'unidentified-chat' };
        state.watch = { ...target, token: request.token, previous: rows.map((row) => row.id), followEnd: nearEnd(), candidates: new Map() };
        return current();
    }
    if (request.action === 'watch-arm') {
        const watch = state.watch;
        if (watch?.token !== request.token || !sameChat(watch)) return { state: 'chat-changed' };
        watch.previous = rows.map((row) => row.id);
        watch.followEnd = nearEnd();
        watch.candidates = new Map();
        const latest = rows.findLast((row) => row.incoming);
        if (request.includeLatest && watch.followEnd && latest)
            watch.candidates.set(latest.id, { firstSeen: performance.now(), interactiveOnly: true });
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
            const view = interactionView(ui).interaction;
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

    if (request.action.startsWith('interaction-')) {
        const ui = state.interaction;
        if (request.action === 'interaction-read') {
            if (!identified) return { state: 'unidentified-chat' };
            if (ui && sameChat(ui) && ui.root && visible(ui.root)) return showInteraction(ui);
            const watch = request.watch ? state.watch : null;
            if (request.watch && (watch?.token !== request.watch || !sameChat(watch) || !nearEnd())) return { state: 'chat-changed' };
            if (!watch) {
                const root = activeDialogs().find((dialog) => /flow/.test(dialog.getAttribute('data-testid') || '') ||
                    isMenuScreen(dialog) && screenOptions(dialog, 'menu').some((item) => item.kind === 'option'));
                if (root) {
                    const mode = /flow/.test(root.getAttribute('data-testid') || '') ? 'flow' : 'menu';
                    if (mode === 'flow' && !screenOptions(root, mode).length && root.querySelector('iframe')) return { state: 'interaction-frame' };
                    state.interaction = { ...target, token: request.token, mode, root, previousDialogs: new Set() };
                    return showInteraction(state.interaction);
                }
            }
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

        if (request.action === 'interaction-dismiss') {
            if (ui.mode !== 'menu') return { state: 'interaction-none' };
            if (!visible(ui.root)) {
                delete state.interaction;
                return { state: 'interaction-complete' };
            }
            if (!ui.dismissed) {
                const close = [...ui.root.querySelectorAll('button, [role="button"]')].find((node) =>
                    enabled(node) && /^(?:fechar|close|voltar|back|cancelar|cancel|×)$/i.test(labelOf(node)));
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
                ui.opening = false;
                return showInteraction(ui);
            }
            const pending = ui.pending;
            if (!pending) return showInteraction(ui);
            const echo = rows.some((row) => !row.incoming && !pending.outgoing.has(row.id) && row.text === pending.label);
            if (ui.mode === 'message' && ui.previousDialogs) {
                const menu = activeDialogs().find((root) => !ui.previousDialogs.has(root) && isMenuScreen(root) && screenOptions(root, 'menu').length);
                if (menu) {
                    Object.assign(ui, { mode: 'menu', root: menu, pending: null });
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
                const view = interactionView(ui);
                const selected = view.items.find((item) => item.kind === pending.kind && item.label === pending.label);
                const selectedState = selected ? pickedState(selected.node) : null;
                if (ui.mode === 'menu' && pending.kind === 'option' && view.items.some((item) => item.kind === 'confirm') &&
                    (selectedState === true || selectedState === null && !pending.confirmBefore)) {
                    ui.pending = null;
                    return { state: 'interaction-confirm', interaction: view.interaction };
                }
                if (ui.mode === 'flow' && selectedState !== null && pending.selected !== null && selectedState !== pending.selected) {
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
            control.node.value = control.option.value;
            control.node.dispatchEvent(new Event('input', { bubbles: true }));
            control.node.dispatchEvent(new Event('change', { bubbles: true }));
            if (changed && ui.watch && state.watch?.token === ui.watch) state.watch.flowScreen = null;
            return showInteraction(ui, 'interaction-filled');
        }
        if (ui.mode === 'flow' && control.fieldType === 'checkbox' && ['true', 'false'].includes(request.value)) {
            const desired = request.value === 'true';
            if (pickedState(control.node) === desired) return showInteraction(ui, 'interaction-filled');
        }
        if (ui.mode === 'flow' && control.fieldType === 'radio' && pickedState(control.node) === true)
            return showInteraction(ui, 'interaction-filled');
        if (control.kind === 'menu' || control.kind === 'flow' || request.asMenu && control.kind === 'button') {
            ui.mode = control.kind === 'flow' ? 'flow' : 'menu';
            ui.previousDialogs = new Set(activeDialogs());
            ui.opening = true;
            control.node.click();
            return { state: 'interaction-opening' };
        }
        if (ui.mode === 'message') ui.previousDialogs = new Set(activeDialogs());
        ui.pending = { kind: control.kind, label: control.label, signature: view.interaction.signature,
            confirmBefore: view.items.some((item) => item.kind === 'confirm'), selected: pickedState(control.node),
            outgoing: new Set(rows.filter((row) => !row.incoming).map((row) => row.id)) };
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

        if (request.action === 'print-start') {
            const firstRow = selection.ids.includes(request.firstId) ? find(request.firstId) : null;
            const lastId = selection.ids.at(-1);
            const lastRow = find(lastId);
            if (!firstRow || !lastRow) return { state: 'print-range-changed' };
            let scroller = null;
            for (let node = firstRow.element.parentElement; node && node !== panel; node = node.parentElement) {
                if (node.contains(lastRow.element) && /auto|scroll|overlay/.test(getComputedStyle(node).overflowY)) {
                    scroller = node;
                    if (node.scrollHeight - node.clientHeight > 2) break;
                }
            }
            const frame = viewport(scroller);
            if (frame.width <= 0 || frame.height <= 0) return { state: 'print-viewport' };
            const start = topOf(firstRow) - frame.y + frame.scroll;
            const end = bottomOf(lastRow) - frame.y + frame.scroll;
            if (end <= start) return { state: 'print-range-changed' };
            selection.capture = { firstId: firstRow.id, lastId, scroller, originalScroll: frame.scroll, start, end };
            return { state: 'ready', frame: { ...frame, start, end } };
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
            const frame = viewport(capture.scroller);
            const referenceStart = find(capture.firstId);
            const referenceEnd = find(capture.lastId);
            if ((referenceStart && Math.abs(topOf(referenceStart) - frame.y + frame.scroll - capture.start) > 2) ||
                (referenceEnd && Math.abs(bottomOf(referenceEnd) - frame.y + frame.scroll - capture.end) > 2))
                return { state: 'print-range-changed' };
            return { state: 'ready', frame: { ...frame, start: capture.start, end: capture.end } };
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
            const rect = button.getBoundingClientRect();
            const x = rect.left + rect.width / 2;
            const y = rect.top + rect.height / 2;
            if (rect.width > 0 && rect.height > 0 && button.contains(document.elementFromPoint(x, y))) {
                pending.dispatched = true;
                return { state: 'click-target', x, y };
            }
        }
    }

    if (!focusEditor()) return { state: 'focus-failed' };
    pending.dispatched = true;
    return { state: 'enter-target' };
})
