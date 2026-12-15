# WhatsBrowser para Windows

Aplicativo WinForms com o site real `web.whatsapp.com` incorporado no Microsoft Edge WebView2. Use a conta do WhatsApp vinculada pelo QR Code, sem WABA.

## Abrir o aplicativo

Baixe a versão atual em [Releases](https://github.com/gasharaujo/WhatsBrowser/releases/latest). Use **WhatsBrowser-win-x64.exe** para abrir direto ou **WhatsBrowser-Setup-win-x64.msi** para instalar e criar um atalho no menu Iniciar. Os arquivos são para Windows x64 e incluem o .NET. O computador precisa do Microsoft Edge WebView2 Runtime.

Para compilar a partir do código com o SDK .NET 10:

```powershell
dotnet restore WhatsBrowser.csproj --packages .packages
dotnet publish WhatsBrowser.csproj -c Release --no-restore -o dist
```

Para reproduzir o executável autônomo e o instalador, instale o WiX 6.0.2 com `dotnet tool install --global wix --version 6.0.2` e execute `./installer/build-release.ps1`. Os dois arquivos ficam em `dist/release`.

## Usar com uma conversa real

1. Abra o app. Se aparecer o QR Code, vincule a sessão em **Aparelhos conectados** no WhatsApp do celular.
2. Abra a conversa desejada no painel do WhatsApp Web e vá para a mensagem mais recente.
3. Na aba **Fluxos**, escolha um fluxo ou clique em **+ Fluxo**. Selecione um bloco no canvas e use **+ Saída** nas propriedades para configurar condição, ação e destino.
4. Clique em **Salvar** para manter o fluxo entre sessões.
5. Para aplicar a regra à última mensagem recebida, clique em **Preparar resposta**. O texto aparece no campo do WhatsApp para revisão e envio.
6. Para responder a novas mensagens da conversa aberta, clique em **Ativar automático**. Se o diálogo de ativação aparecer e o quick reply ou menu já estiver na conversa, marque **Processar também a última mensagem interativa recebida**. Clique em **Pausar automático** quando terminar.

O aplicativo pausa o automático se você trocar a conversa ou alterar as regras. Ao navegar pelo histórico, volte ao fim da conversa para retomar o acompanhamento. Se o campo já contiver um rascunho, ele é preservado. A leitura e o envio usam a conversa aberta no WhatsApp Web.

### Enviar a primeira mensagem

Em **Fluxos → Mensagem inicial…**, configure o texto e clique em **Aplicar**. Marque **Enviar ao iniciar a automação, sem confirmação** para enviar assim que clicar em **Ativar automático** na conversa aberta. Com a opção desmarcada, o diálogo permite enviar a mensagem ou só ativar. Clique em **Salvar** para manter a configuração do fluxo.

Use **Pausar automático** para interromper a execução após a ação em curso. **Continuar de onde parou** retoma uma pausa recuperável na mesma conversa, com o bloco e as variáveis da execução. Para começar uma nova execução, use **Ativar automático**.

Em **Opções do fluxo (⋯)**, **Pausar automático ao finalizar** vem ativado. Ao executar uma saída com destino **Finalizar e pausar**, o app termina a última ação e pausa o automático. Desmarque a opção se quiser voltar ao início e aguardar outra mensagem.

### Enviar arquivos pelo fluxo

Na saída de um bloco, escolha **Enviar arquivos** e clique em **Selecionar arquivos…**. Escolha um ou mais arquivos e salve o fluxo. Quando a condição corresponder, o app seleciona os arquivos no WhatsApp como documentos e confirma o envio na conversa aberta.

Os arquivos continuam no local escolhido. O JSON do fluxo guarda apenas referências. Ao usar o fluxo em outro computador, selecione novamente os arquivos daquela saída.

### Diagnóstico

Clique em **Diagnóstico** no cabeçalho para acompanhar os eventos recentes. O histórico local registra blocos, comandos, tentativas, resultados e o motivo da pausa. Em uma falha, o app também registra a estrutura dos controles visíveis no WhatsApp. Use **Capturar controles atuais** para registrar outra leitura, por exemplo, depois de abrir o formulário manualmente. Essa leitura não clica em nenhum controle.

Use **Salvar relatório…** para gerar o arquivo JSON que pode ser anexado no chat. O relatório contém referências anônimas para correlacionar mensagens e campos. Textos da conversa, valores digitados, código dos scripts e conteúdos do console ficam fora do arquivo. O histórico continua disponível após fechar o app e conserva os eventos mais recentes até o limite do arquivo.

### Canvas de várias interações

Cada bloco com regras aceita várias saídas. Use **↑** e **↓** para ordenar e definir qual condição tem prioridade. As ações disponíveis são **Enviar texto**, **Selecionar opção**, **Enviar arquivos** e **Não enviar**. A seleção aceita o rótulo ou o número exibido na ordem do WhatsApp, começando em **1**.

Clique em um conector de saída e depois no bloco de destino para ligar os dois. Por padrão, o bloco recebe conexões pelo topo e envia pela parte inferior. Clique com o botão direito no conector para colocá-lo em qualquer face. Você também pode selecionar o **Destino** nas propriedades.

**Esperar entrada** define se o bloco de destino aguarda uma nova mensagem ou a próxima tela de formulário. Desmarque a opção para usar a entrada atual ao chegar ao bloco. Se o bloco inicial estiver desmarcado, ele roda ao iniciar a automação.

Arraste os títulos para mover os blocos e segure **Shift** para encaixá-los na grade. **Alinhar blocos** organiza o canvas pelas conexões. Arraste o fundo para navegar ou clique nele para recolher as propriedades. Use a roda para alterar o zoom e **Enquadrar** para ver o conjunto. O app lembra o zoom e a posição de cada canvas. **Maximizar canvas** (⛶) ocupa a área do WhatsApp na janela. Clique no botão novamente para restaurar o painel. **Testar** aceita uma mensagem por linha e mostra as ações que seriam executadas.

Selecione um bloco no canvas e use **Ctrl+C** para copiar e **Ctrl+V** para colar. A cópia tem seu próprio identificador e conserva os destinos que existem no fluxo onde foi colada. Você também pode copiar e colar pelo menu **⋯** do canvas.

Use **Testar trecho…** para escolher o primeiro e o último bloco, incluindo a execução do último. O teste segue as conexões e condições do fluxo. **Executar mensagens** simula as interações digitadas. **Executar no WhatsApp** aplica o trecho à conversa aberta após confirmação. A execução parcial começa no bloco selecionado e pula a mensagem inicial do fluxo.

### Scripts no canvas

**Script pré-saída** roda antes de avaliar as condições. **Script completo** usa o JavaScript do bloco e uma única ligação para o próximo bloco. Desative o script completo para voltar às saídas configuradas no bloco. Os fluxos da versão anterior continuam disponíveis.

Abra **Cheat sheet**, no canto superior direito de qualquer editor de scripts, para consultar a sintaxe e ver exemplos.

O script recebe `Message` com o texto original, `options` com pares `[rótulo, descrição]` ou listas `[rótulo]` e `fields` com os nomes e tipos dos campos da tela atual. Os nomes vêm dos controles exibidos no WhatsApp.

- `send("texto")` envia uma mensagem na conversa da automação.
- `menu(2)` ou `munu(2)` escolhe a segunda opção. Se for uma lista, a automação a abre e confirma a escolha quando o WhatsApp apresenta um botão de confirmação.
- `flow()` preserva os valores dos campos e aciona o botão de avanço. Na tela de confirmação, também usa **Enviar**.
- `sleep(2)` pausa por dois segundos entre as ações. Aceita frações de segundo, como `sleep(0.5)`. A simulação mostra a pausa prevista.
- Se uma ação falhar e puder ser retomada, a execução tenta mais uma vez após cinco segundos. Quando o envio já tiver sido acionado, o app mantém o estado da confirmação.
- `flow({Nome: "Ana"})` preenche o campo e usa o botão de avanço ou envio quando ele pode ser identificado.
- `flow("Ana", "resposta 2")` preenche os campos na ordem em que aparecem na tela atual. Aceita textos, números e valores booleanos. Campos após a última resposta mantêm seus valores.
- Em campos de rádio, passe um número a partir de 1 ou o rótulo da opção entre aspas. `flow({"Tipo de atendimento": 2})` seleciona a segunda opção do campo. Na forma posicional, use, por exemplo, `flow("Ana", 2)` quando o rádio for o segundo campo.
- `setvar("pedido", {cliente: {nome: "Ana"}})` disponibiliza `{{pedido[cliente][nome]}}` no texto, nas condições e na seleção de opção. As variáveis duram até o fim da execução.

O JavaScript também pode usar `input` para ler o texto tratado. Ao retornar um texto com `return`, ele vira a entrada das condições no script pré-saída ou do próximo bloco que reutilizar a entrada.

### Regex e normalização

Em **Condição**, selecione **Regex** e informe a expressão completa no formato `/padrão/flags`. Exemplo `/^pedido\s+\d+$/i` corresponde a “Pedido 42”.

**Normalizar entrada** aplica esta transformação antes de avaliar as condições:

```js
entrada.normalize("NFD")
  .replace(/[\u0300-\u036f]/g, "")
  .replace(/[^a-zA-Z0-9 ]/g, "")
  .replace(/\s+/g, " ")
  .trim()
```

### Respostas prontas

Na aba **Respostas prontas**, **Salvar resposta** sempre cria uma entrada. Para editar, selecione o título, altere os campos e clique em **Atualizar**. Com uma conversa aberta, clique em **Enviar** para enviar a mensagem. A barra inferior informa se a mensagem apareceu na conversa ou se a confirmação está pendente. Um rascunho diferente é preservado.

### Web

Abra **Web** para navegar, pesquisar na barra de endereço e abrir abas com **+**. A barra de favoritos fica abaixo do endereço. Clique na estrela para salvar a página em uma pasta. Clique com o botão direito na barra para criar uma pasta. Na aba **Favoritos**, use **Nova pasta** para criar também subpastas e **Editar / mover** para reorganizar. O app restaura as abas abertas e a última selecionada.

| Atalho | Ação |
| --- | --- |
| Ctrl+L ou F6 | Selecionar o endereço |
| Ctrl+T / Ctrl+W | Abrir / fechar aba |
| Ctrl+Shift+T | Reabrir aba fechada na sessão |
| Ctrl+Tab / Ctrl+Shift+Tab | Alternar abas |
| Ctrl+1 a Ctrl+9 | Ir a uma aba. Ctrl+9 vai à última |
| Alt+← / Alt+→ | Voltar / avançar |
| Ctrl+R / Ctrl+Shift+R | Recarregar / recarregar sem cache |
| Ctrl+F | Buscar na página |
| Ctrl+D | Adicionar ou editar favorito |
| Ctrl+Shift+B | Mostrar ou ocultar a barra de favoritos |
| Ctrl+Shift+O | Organizar favoritos |

A aba Web usa Chromium pelo WebView2 e tem um perfil de navegação separado. O WhatsApp aparece ao lado por padrão. Use o botão **Expandir Web** ao lado do endereço para navegar em toda a janela. **Desacoplar ferramentas** move as abas de trabalho para uma janela independente. **Acoplar ao WhatsApp** reúne as abas e a conversa na janela principal. A execução continua ao trocar de aba, expandir a área de trabalho ou mover as ferramentas.

### Menus, quick replies e WhatsApp Flows

Na aba **Interações**, clique em **Ler conversa** para ver o texto e os controles da última mensagem recebida. Selecione uma resposta rápida, abra um menu para escolher um item ou abra um formulário do WhatsApp Flow. A lista acompanha os controles de cada tela. Para preencher um campo, selecione-o, digite o valor e clique em **Preencher**.

Clique em **Simular bloco** para editar um bloco de teste com a mensagem recebida ou com o formulário aberto. O app salva o rascunho automaticamente e o restaura ao reabrir. **Carregar do fluxo** copia um bloco existente para o rascunho. **Copiar bloco** permite colá-lo com **Ctrl+V** no canvas.

A aba **Resultado** mostra a saída, o destino e as ações previstas. A aba **Console** mostra `console.log`, `console.info`, `console.warn` e `console.error`. Com a automação pausada, o simulador abre menus e formulários reconhecidos para ler seus itens e campos. Se a leitura demorar, o simulador avisa e roda com a última captura disponível.

Na janela do bloco de teste, **Simular bloco** mostra o resultado previsto. **Executar no WhatsApp** aplica as ações desse bloco na conversa aberta e mostra o resultado em **Resultado**. Se o automático estiver ativo, ele é pausado antes da execução manual.

Os editores de script do canvas e do simulador destacam a sintaxe JavaScript. Use **Ctrl+Espaço** para abrir as sugestões e **Enter** ou **Tab** para selecionar uma delas.

No canvas, **Selecionar opção** aceita número ou rótulo em quick replies, menus e formulários. A condição **Opção disponível** avalia o rótulo exibido. Para preencher formulários, use `flow({...})` no script de um bloco.

O script recebe em `options` os itens da lista ou as respostas rápidas. `fields` reúne os nomes e tipos dos campos da tela atual. A automação também pode preencher campos e avançar em formulários exibidos em um quadro separado, quando os controles são identificados.

### Print da conversa

Abra a conversa e vá até o trecho desejado. Clique em **Print da conversa**, selecione a primeira mensagem e clique em **Capturar PNG**. O app rola até o fim da conversa e reúne as capturas do WhatsApp Web, incluindo as mídias renderizadas durante a rolagem. Ao terminar, ele restaura a posição inicial.

O perfil do WhatsApp Web, os fluxos e as respostas prontas ficam em `%LOCALAPPDATA%\WhatsBrowser`. O app usa o mesmo perfil a cada abertura. A biblioteca incorpora o fluxo salvo na versão anterior como **Fluxo principal**.

## Preparação para Android

O arquivo `RuleEngine.cs` reúne o motor e o formato JSON versionado, independentes do WinForms e da WebView2. O acesso à conversa fica em `WhatsAppBridge.js`. A interface e o transporte entre o app e a WebView ficam na camada Windows. **Importar** e **Exportar** permitem levar o fluxo para uma futura versão.
