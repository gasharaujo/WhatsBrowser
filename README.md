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
3. Na aba **Fluxos**, escolha um fluxo ou clique em **+ Fluxo**. A entrada inicial abre o canvas. Na entrada selecionada, use **+ Saída** para configurar uma condição, uma resposta e a próxima entrada.
4. Clique em **Salvar** para manter o fluxo entre sessões.
5. Para aplicar a regra à última mensagem recebida, clique em **Preparar resposta**. O texto aparece no campo do WhatsApp para revisão e envio.
6. Para responder a novas mensagens da conversa aberta, clique em **Ativar automático** e confirme a conversa no diálogo. Se o quick reply ou o menu já estiver na conversa, marque **Processar também a última mensagem interativa recebida**. A barra inferior mostra a entrada em que o fluxo está aguardando. Clique em **Pausar automático** quando terminar.

O aplicativo pausa o automático se você trocar a conversa ou alterar as regras. Ao navegar pelo histórico, volte ao fim da conversa para retomar o acompanhamento. Se o campo já contiver um rascunho, ele é preservado. A leitura e o envio usam a conversa aberta no WhatsApp Web.

### Enviar a primeira mensagem

Em **Fluxos → Mensagem inicial…**, configure o texto, marque a opção de envio e aplique. Clique em **Salvar** para manter a configuração. Na conversa aberta, clique em **Ativar automático** e escolha **Enviar e ativar** para mandar a mensagem inicial uma vez. O fluxo então aguarda a primeira resposta na entrada inicial. Escolha **Só ativar** para retomar a conversa sem repetir a mensagem. **Testar** mostra o envio inicial antes das interações digitadas.

### Canvas de várias interações

Crie várias saídas numa entrada e use **↑** e **↓** para definir a ordem. Para cada mensagem, a primeira condição que corresponder é aplicada. Em **Próxima**, escolha uma entrada existente, clique em **+ Próxima entrada** ou ligue a saída clicando no ponto da direita e depois na entrada de destino. Marque **Avançar sem esperar nova mensagem** no bloco para passar a mesma entrada ao próximo. As ações de formulário aguardam a atualização da tela. **Finalizar e voltar ao início** encerra o caminho atual. Uma mensagem sem condição correspondente mantém a entrada atual.

Use a ação **Não enviar nada** para executar só a transição da saída. Combine com **Qualquer mensagem** para encaminhar a entrada ao próximo bloco sem filtro.

Arraste os títulos para mover os blocos e o fundo para navegar. Use a roda para alterar o zoom e **Enquadrar** para ver o conjunto. **Testar** aceita uma mensagem por linha e mostra a saída, a resposta e a próxima entrada de cada interação. Você pode executar lotes sucessivos no mesmo teste.

### Scripts no canvas

Escolha **Executar JavaScript** numa saída. O script roda localmente com acesso a `input` (entrada avaliada), `message` (texto original), `options` (lista com `id`, `kind` e `label`) e `variables` (dados mantidos durante a execução do fluxo). A próxima ativação começa com variáveis vazias.

```js
const pedido = input.match(/pedido\s+(\d+)/i);
variables.numero = pedido?.[1] ?? "";
return variables.numero;
```

Com **Avançar sem esperar nova mensagem**, o texto de `return` vira a entrada das próximas condições. No exemplo, o próximo bloco pode testar uma regex para o número do pedido. Sem `return`, a entrada é preservada. O script usa dados locais com limites de execução e a própria ação não envia mensagem.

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

### Menus, quick replies e WhatsApp Flows

Na aba **Interações**, clique em **Ler conversa** para ver o texto e os controles da última mensagem recebida. Selecione uma resposta rápida, abra um menu para escolher um item ou abra um formulário do WhatsApp Flow. A lista acompanha os controles de cada tela. Para preencher um campo, selecione-o, digite o valor e clique em **Preencher**.

No canvas, escolha uma **Ação** para cada saída. Use **Quick reply**, **Selecionar item do menu**, **Abrir WhatsApp Flow**, **Usar controle do formulário** ou **Preencher campo do formulário**. Informe o rótulo exibido pelo WhatsApp e o valor nos passos de preenchimento. A condição **Opção disponível** permite avaliar o rótulo. Quando o fluxo do canvas abre um formulário, use a próxima entrada para reagir à tela exibida. Para um menu, informe o rótulo do item a selecionar. O campo opcional **Abre menu** identifica o botão exato que abre a lista.

As ações dependem dos controles exibidos pelo WhatsApp Web. Quando um formulário abre em um quadro isolado, complete-o diretamente no painel do WhatsApp Web.

### Print da conversa

Abra a conversa e vá até o trecho desejado. Clique em **Print da conversa**, selecione a primeira mensagem e clique em **Capturar PNG**. A imagem captura os pixels do WhatsApp Web até a última mensagem carregada na lista, incluindo as mídias que estiverem renderizadas. Em trechos longos, o app rola a conversa durante a captura e restaura a posição inicial.

O perfil do WhatsApp Web, os fluxos e as respostas prontas ficam em `%LOCALAPPDATA%\WhatsBrowser`. O app usa o mesmo perfil a cada abertura. A biblioteca incorpora o fluxo salvo na versão anterior como **Fluxo principal**.

## Preparação para Android

O arquivo `RuleEngine.cs` reúne o motor e o formato JSON versionado, independentes do WinForms e da WebView2. O acesso à conversa fica em `WhatsAppBridge.js`. A interface e o transporte entre o app e a WebView ficam na camada Windows. **Importar** e **Exportar** permitem levar o fluxo para uma futura versão.
