# Changelog

Todas as alterações relevantes deste projeto são documentadas aqui. O formato inspira-se em
[Keep a Changelog](https://keepachangelog.com/) e o versionamento segue [SemVer](https://semver.org/).

## [Por publicar]

### Discos

- **A app passa a olhar para todos os discos do servidor, e não só para o do sistema.** O cartão **Disco**, a lista de
  servidores, a Visão geral, o modo compacto, os widgets, o histórico e as notificações mostram o disco mais cheio. Um
  servidor com um disco de dados quase cheio pode passar a **Atenção** ou **Crítico** depois desta atualização, mesmo
  com o disco do sistema folgado.
- **A página do servidor lista os discos.** Com dois ou mais, a nova secção **Discos** mostra o nome, o caminho, a
  percentagem e o espaço usado de cada um, e o cartão **Disco** diz qual é o mais cheio. Com um só disco, a página
  mantém-se como estava.
- **O aviso da Visão geral diz qual é o disco** quando o problema é o disco e o servidor tem mais do que um.
- **No histórico, os valores de disco passam a ser os do disco mais cheio** a partir desta versão. Os valores já
  guardados não mudam, por isso o gráfico pode dar um salto no dia da atualização.
- Tamanhos a partir de 1024 GB aparecem em TB, também na memória.
- Os nomes e os caminhos dos discos ficam no ecrã: não são guardados no histórico nem no ficheiro dos widgets.

## [1.1.31] — 2026-12-29

### Texto grande

- **Na janela mais estreita com texto grande, os textos ficam dentro da página.** Com o texto do Windows acima de
  100 % e a janela na largura mínima, a linha de estado e os botões da página do servidor, a opção de entrar com
  palavra-passe, o nome do ficheiro da chave no editor, os exemplos dentro dos campos e os botões **Limpar histórico**
  e **Repor histórico** das Definições passavam para fora do botão, do campo ou da página. Agora passam para a linha
  seguinte, crescem com o texto ou terminam com reticências.
- **A linha «A procurar servidores SSH na tua rede local…» da Visão geral passa para a linha seguinte** quando não
  cabe, em vez de ficar cortada.
- Com o texto a 100 % e uma janela de largura normal, o aspeto da app mantém-se.

### Visão geral e containers

- **Uma leitura antiga da lista de servidores que termina tarde já não substitui uma mais recente**, na Visão geral
  e em Serviços e containers.
- **Os serviços e containers de um servidor removido durante uma recolha já não voltam a aparecer.** Fica um caso
  muito raro, quando a leitura da lista de servidores falha várias vezes seguidas, em que esses dados ainda podem
  voltar a aparecer.

### Interno

- A verificação automática do layout mede também cada ecrã com a janela na largura mínima da app.

## [1.1.30] — 2026-12-29

### Texto grande

- **O histórico já não corta letras com o texto do Windows a 225 % numa janela estreita.** Com a janela na largura
  mínima, o botão **30 dias** perdia a última letra e a data do período perdia o último algarismo do ano. Agora os
  botões mais curtos cedem o espaço que não usam ao mais longo, e a data passa para a linha seguinte quando não cabe.
  A 100 % o aspeto mantém-se.

## [1.1.29] — 2026-12-26

### Versão

- **O mesmo código da app que a 1.1.28.** A 1.1.28 não chegou à Microsoft Store, que continua na 1.1.27. A 1.1.29
  não muda nada na app em relação à 1.1.28: o número da versão sobe para que o pacote da Microsoft Store possa
  levar uma correção no arranque. As novidades desde a 1.1.27 estão na 1.1.28, abaixo.

## [1.1.28] — 2026-12-25

### Texto grande

- **Os outros ecrãs também se adaptam ao texto grande do Windows.** Com o tamanho do texto do Windows acima de 100 %,
  o painel geral, a lista de servidores, o detalhe do servidor, os contentores e serviços, o histórico, as boas-vindas,
  a barra lateral e o modo compacto deixam de ter linhas de altura fixa: os cartões, as linhas e os botões crescem com
  o texto e as colunas reorganizam-se quando já não cabem. No modo compacto, CPU, RAM e DISCO passam para cima dos
  valores quando não cabem na mesma linha. Os nomes que ainda ficam cortados na barra lateral, no histórico e nas
  listas de contentores e serviços terminam com reticências e aparecem completos ao passar o rato. A 100 % o aspeto
  mantém-se.

### Definições

- **Mudar o tamanho do texto do Windows com a app aberta acerta todas as linhas.** Na 1.1.27, depois de mudar o
  tamanho do texto em Definições do Windows › Acessibilidade, parte dos textos do painel geral e das Definições
  ficava com a altura de linha antiga até reiniciar a app: com texto maior, as linhas sobrepunham-se; com texto
  menor, ficavam espaços a mais. A app perdia o rasto de alguns textos ainda visíveis. Passa a encontrá-los todos,
  incluindo os de ecrãs já visitados e de janelas abertas.

### Widget

- **O widget deixa de mostrar um nome antigo depois de um fecho inesperado.** A lista de servidores é guardada antes
  do resumo do widget. Se a app fechasse entre as duas gravações, ou se a gravação do widget falhasse, o widget
  podia continuar a mostrar o nome antigo de um servidor renomeado, ou um servidor ocultado ou removido, até à
  primeira leitura do arranque seguinte. Agora, ao arrancar, a app compara o último resumo com a lista guardada e
  corrige-o logo: tira os servidores ocultados ou removidos e põe os nomes atuais. As leituras e a hora delas ficam
  como estavam, e o arranque não espera pela rede. Tudo fica neste PC: a app só lê o ficheiro `widget-state.json`
  que ela própria escreveu.

## [1.1.27] — 2026-12-25

### Definições

- **Mudar o tamanho do texto do Windows já não fecha a app.** Na 1.1.26, com a app aberta e depois de abrir as
  Definições, mudar o tamanho do texto em Definições do Windows › Acessibilidade podia fechar a app sem aviso. Ao
  ajustar a altura das linhas, a app ainda encontrava textos de um ecrã já fechado. Passa a ignorá-los.

## [1.1.26] — 2026-12-23

### Definições

- **As Definições adaptam-se ao texto grande do Windows.** Com o tamanho do texto do Windows acima de 100 %
  (Definições do Windows › Acessibilidade › Tamanho do texto), as linhas de texto deixam de ficar apertadas umas
  contra as outras: a altura de cada linha cresce na mesma proporção do texto. Os botões do tema ficam todos com a
  mesma largura, a que o maior nome precisa nesse tamanho, e os cartões de ligações reorganizam-se logo que o
  tamanho do texto ou a largura da janela muda, sem cortar texto. A 100 % nada muda. Os outros ecrãs usam os
  mesmos estilos de texto; onde um texto está num espaço de altura fixa (modo compacto, cartões de métricas do
  servidor, resumo do painel geral, linhas dos contentores e serviços, caminho de navegação, nome da aplicação na
  barra lateral), a altura da linha fica como estava, para não cortar texto, até esses ecrãs serem adaptados.

### Notificações

- **Um servidor já em baixo ou crítico ao arrancar passa a avisar.** Quando a primeira leitura de um servidor (ao
  abrir a app, ao adicioná-lo de novo, ao mudar o sistema ou depois de um estado desconhecido) mostra um problema,
  aparece o aviso normal: crítico logo, em baixo só na segunda falha seguida, para uma falha passageira não avisar.
  Uma primeira leitura saudável ou com aviso continua em silêncio. O mesmo problema não volta a avisar, nem depois
  de reiniciar a app: o último problema avisado por servidor fica só neste PC, no ficheiro `alert-state.json`
  (identificador do servidor, em baixo ou crítico, hora). Fica registado só depois de o Windows mostrar o aviso;
  com as notificações desligadas nada é registado e ligá-las não envia avisos antigos. Remover o servidor apaga o
  registo. Os textos dos avisos não mudam. A política de privacidade passa a dizê-lo.
- **Servidor removido e adicionado de novo.** Um aviso de em baixo ou crítico que chega depois de o servidor ser
  removido deixa de aparecer; o servidor adicionado de novo, se continuar com o problema, avisa uma vez por si.

### Histórico

- **Remover um servidor apaga também o histórico dele.** Depois de confirmares e de o servidor ser removido, os
  registos dele no histórico de métricas deste PC são apagados, incluindo os que ainda estavam por gravar. O diálogo
  de confirmação passa a dizer que a configuração e o histórico são removidos. Se nesse momento não for possível
  alterar o ficheiro do histórico, a remoção continua normalmente, a app tenta de novo mais tarde e, no pior caso,
  os registos desaparecem dentro dos 30 dias. Ocultar, editar, mudar o sistema ou restaurar uma cópia de segurança
  não apagam histórico. A política de privacidade passa a dizê-lo.

### Sobre

- **Licenças de terceiros.** Em Definições › Dados e servidores, o cartão Sobre tem um botão novo, "Licenças de
  terceiros", à esquerda de "Ver no GitHub". Abre um diálogo com todo o software de terceiros que a app usa: o
  nome de cada componente e, por baixo, o copyright e a licença, incluindo o texto completo da licença MIT dos
  ícones Hugeicons. O texto vem dos ficheiros de avisos instalados com a app: primeiro
  `Notices/THIRD-PARTY-NOTICES.md` e depois cada ficheiro de avisos adicional (`Notices/THIRD-PARTY-NOTICES.*.md`),
  por ordem do nome. São lidos neste PC quando o diálogo abre, sem acesso à rede. Cada ficheiro é lido à parte: se um
  tiver outro formato, aparece como texto simples e os outros continuam formatados. Se algum não puder ser lido, os
  outros aparecem na mesma e o diálogo diz que faltam avisos. Os avisos aparecem no idioma original e os endereços são texto
  selecionável, não ligações. Em janelas estreitas ou com texto grande, os botões passam para baixo do título e
  nunca ficam cortados.

### Métricas

- **O disco dos Macs passa a mostrar o espaço real.** Em APFS, o `df` dá para `/` o uso só do volume de sistema,
  que é pequeno, e o tamanho e o espaço livre do contentor inteiro. A app usava o primeiro e mostrava, por exemplo,
  7% num Mac com o disco 60,2% cheio. Passa a calcular o uso como tamanho menos espaço livre, com o mesmo comando.
  A percentagem de disco dos Macs sobe para o valor real, o gráfico do histórico mostra um degrau nesse momento e
  podem aparecer avisos de disco que antes faltavam. Linux não muda.

## [1.1.25] — 2026-12-22

### Ecrã de boas-vindas

- **"Agora não" e "Explorar primeiro" ficam lembrados.** Quem fecha o ecrã de boas-vindas com "Agora não" (em
  qualquer passo) ou com "Explorar primeiro" (no passo 3) deixa de o ver nos arranques seguintes, mesmo sem
  servidores. A escolha fica só neste PC, no ficheiro `onboarding-settings.json`, e adicionar ou remover servidores
  não a repõe. Os outros botões, navegar para outro sítio e fechar a app continuam a dispensá-lo só até fechar a
  app. Um ficheiro em falta ou ilegível não impede o arranque: o ecrã volta a aparecer. O aspeto e os textos não
  mudam. A regra H-UI6-2 e a política de privacidade passam a dizê-lo.

### Empacotamento

- **Licença e avisos de terceiros no pacote.** O MSIX passa a levar a licença MIT (`Notices/LICENSE.txt`) e os
  avisos de terceiros (`Notices/THIRD-PARTY-NOTICES.md`), iguais byte a byte aos ficheiros do repositório. O CI
  verifica-os no pacote construído e falha se faltarem ou forem diferentes. A app não muda.

### Área de notificação

- **O ícone volta a ser criado depois de uma falha.** As novas tentativas correm na thread da interface, por isso
  passam a funcionar, e param quando a app está a fechar (#142, #145). As mensagens do Windows vão sempre para a
  instância ativa, o que corrige uma falha possível depois de uma nova tentativa (#139).

### Monitorização

- **Sistema detetado na ligação.** Um servidor guardado sem testar a ligação mostra as métricas em vez do aviso de
  sistema não suportado (#141).
- **Servidores removidos.** Uma leitura que acaba depois de o servidor ser removido já não o traz de volta (#150), e
  um aviso antigo já não aparece quando o mesmo servidor é removido e adicionado de novo; os alertas de servidor em
  baixo e críticos continuam a aparecer sempre (#146). Os recursos de um monitor são libertados quando ele termina
  (#144).
- **Resposta demasiado grande.** Um comando SSH que passa o limite de tamanho para logo, em vez de esperar pelo tempo
  limite (#140).
- **Lista de serviços ilegível.** Se a resposta do systemd ou do launchd não puder ser lida, a app mostra um erro em
  vez de uma lista vazia (#148).

### Segurança

- **Chave do servidor através de um servidor intermédio.** Quando a chave muda depois da primeira verificação, o
  aviso mostra as duas impressões digitais e o caminho (#147).
- **Confiança que não foi possível guardar.** Se a gravação falhar, a app volta a ler o ficheiro em vez de manter a
  alteração em memória até fechar (#143).

### Janela e histórico

- **Posição da janela inválida.** Um valor extremo no ficheiro da posição da janela já não impede o arranque (#153).
- **Mudança da hora.** O gráfico do histórico mantém as marcas do eixo quando a hora muda (#154).

## [1.1.24] — 2026-12-13

### Documentação

- **Notas da Microsoft Store a partir da 1.1.21.** A Store já oferece a 1.1.21, por isso o texto "What's new" (en-US,
  pt-PT, pt-BR) passa a descrever só o que muda para quem vem da 1.1.21: a secção da política de privacidade sobre
  clientes de IA, o comando `serveralyzer-mcp` e as alterações internas da 1.1.23. Deixa de anunciar a carga média e
  as páginas de módulos, que já estavam na Store. O código da app não muda.
- **"Por publicar" corrigido.** A carga média e o esquema v3 do histórico (#95) saíram na 1.1.12 e passam para essa
  versão neste ficheiro.

## [1.1.23] — 2026-12-11

### Extensões (interno)

- **Ações remotas iniciadas pelo utilizador (ADR-035).** O código ganha uma forma de uma build acrescentar ações
  num servidor que o utilizador inicia com um clique: cada ação corre só com um gesto de uso único emitido nesse
  clique, nunca a partir do ciclo de monitorização, e só num servidor cuja chave já é confiada. A build deste
  repositório não regista nenhuma ação, por isso a app não muda. A política de privacidade em inglês passa a
  mencioná-lo (#129).
- **Leituras e ações com tipo próprio.** Cada comando remoto passa a dizer se é uma leitura ou uma ação, e a sessão
  SSH recusa um comando cujo texto não corresponda ao tipo (#130).

## [1.1.22] — 2026-12-08

### Extensões (interno)

- **Comando `serveralyzer-mcp` no pacote.** O pacote passa a declarar o comando `serveralyzer-mcp`, que um cliente
  de IA instalado no dispositivo pode chamar. O executável deste repositório por trás do comando só escreve
  "ServerAlyzer is not running or the AI connection is off" e termina com um código de erro: não lê nada, não abre
  nada e não envia nada. O nome do comando e o do executável ficam fixos depois de publicados, porque a
  configuração dos clientes aponta para eles (#126).

### Documentação

- **Clientes de IA na política de privacidade.** Os três ficheiros de privacidade (en, pt-PT, pt-BR) ganham uma
  secção sobre clientes de IA instalados no dispositivo: se ligar um, o ServerAlyzer não envia nada; o cliente pode
  enviar o que lê ao serviço de IA que usa, segundo as regras desse serviço; palavras-passe, chaves, tokens, registos
  e dados da licença nunca são partilhados, e os nomes de servidores, contentores, imagens, serviços e máquinas
  virtuais são (#127).

## [1.1.21] — 2026-12-04

### Produto

- **Campos e botões secundários visíveis no tema claro.** As caixas de texto, as listas de escolha, os botões
  secundários e os botões de intervalo do histórico passam a ter um fundo cinzento opaco (#E8E8E8), como no Figma,
  em vez de um branco translúcido que quase desaparecia sobre os cartões claros. O tema escuro e o Alto Contraste
  não mudam (#124).

## [1.1.20] — 2026-12-04

### Extensões (interno)

- **O conteúdo deixa de se ver por trás do "‹ Definições".** Numa página aberta a partir das Definições, o conteúdo
  que sobe ao fazer scroll desaparece na margem de baixo do "‹ Definições", em vez de aparecer por trás dele. É um
  recorte, não um fundo: o material da janela continua por trás, igual nos temas escuro e claro e em Alto Contraste
  (#122).
- **Caminho de volta dentro de uma página aberta a partir das Definições.** Estas páginas podem agora usar o mesmo
  caminho de volta interno das páginas de servidor (#118): num estado interno, trocam o "‹ Definições" por um seu
  ("‹ Lista"), que volta ao estado anterior da página em vez de ir para as Definições. Ao limpá-lo, o "‹ Definições"
  volta. As páginas que não usam isto não mudam (#122).

## [1.1.19] — 2026-12-01

### Extensões (interno)

- **Caminho de volta dentro de uma página de servidor.** Uma página de servidor que desenha o seu próprio cabeçalho
  pode, num estado interno, trocar o "‹ servidor" do shell por um caminho de volta seu ("‹ Lista"), que volta ao
  estado anterior da página em vez de ir para o servidor. Ao limpá-lo, o "‹ servidor" volta. A página também pode
  pedir ao shell que ponha o foco no seu título de nível 1 quando muda de estado. Um texto vazio ou uma ação que falha
  devolvem o caminho de volta habitual. As páginas que não usam isto não mudam, e os ecrãs existentes também não
  (#118).

## [1.1.18] — 2026-12-01

### Extensões (interno)

- **Título das páginas de servidor.** Uma página de servidor escolhe como o título aparece: só o título (o
  predefinido), "Título · servidor", "servidor · Título", ou nenhum, quando a própria página desenha o seu cabeçalho e
  o shell mantém só o caminho de volta. As páginas que já usam `TitleNamesServer` continuam iguais, e os ecrãs
  existentes não mudam (#115).

## [1.1.12] — 2026-11-18

### Produto

- **Carga média no detalhe do servidor.** O cartão de CPU mostra a carga de 1, 5 e 15 minutos e o número de CPUs,
  quando o servidor a reporta (#95).
- **Histórico na versão 3 do esquema.** O histórico local ganha uma coluna para a carga de 1 minuto. A migração
  mantém todas as amostras antigas. Atenção: depois de a nova versão abrir o histórico, uma versão anterior da app
  deixa de o conseguir usar. Desliga o histórico, mas não apaga nem altera os dados, e volta a funcionar ao reinstalar
  a versão nova (#95).

## [1.1.7] — 2026-10-17

Interface redesenhada e novas funcionalidades desde o ServerAlyzer 1.1. Publicada na **Microsoft Store** como
pacote **1.1.7.0** (x64), construído a partir da tag [`v1.1.7`](https://github.com/pedroloyola/ServerMonitor/releases/tag/v1.1.7)
(commit `1ff0fe3`). A app continua local-first, sem conta e sem telemetria.

### Produto

- **Novo visual.** Barra lateral com Visão geral, Servidores, Histórico e Definições; página de detalhe por
  servidor; modo compacto e widget do Windows 11 refeitos; melhor suporte a teclado, leitores de ecrã e alto
  contraste (#13, #14, #16, #18, #23, #25, #27, #29, #32, #36, #38, #40, #42).
- **Configuração mais simples.** Guia de início, servidores a partir do ficheiro de configuração SSH,
  sugestão das chaves privadas habituais da pasta `.ssh` e teste de ligação passo a passo (#6, #10).
- **Jump hosts.** Servidores alcançados através de um único jump host (ProxyJump), com a chave do jump host
  verificada à parte (#7, #8, #9).
- **Cópia de segurança encriptada.** Servidores, chaves de host confiáveis e palavras-passe guardados num ficheiro
  protegido por uma frase-passe à escolha; os ficheiros de chave privada nunca são incluídos (#11).
- **Pesquisa na rede local só a pedido.** A app deixa de abrir um listener mDNS no arranque ou em segundo plano. A
  pesquisa começa por ação explícita na Visão geral vazia ou em Definições › Dados e servidores, nunca varre portas
  nem intervalos de endereços e termina ao fim de cerca de 40 s sem servidores novos, ou de 10 minutos
  (#47, #52, #62, #63).
- **.NET incluído no pacote.** O MSIX é self-contained para a app e para o WidgetProvider: deixa de ser preciso
  instalar o .NET 10. O Windows App Runtime continua a ser uma dependência de framework instalada pela Store
  (#48, #53).
- **Idioma.** Numa instalação nova, a app usa o primeiro idioma inglês ou português das preferências de idioma do
  Windows: pt-BR → pt-BR, outro `pt*` → pt-PT, inglês ou nenhum dos dois → en-US.
  Uma escolha de idioma já guardada nunca é substituída e mantém-se entre arranques, incluindo "Utilizar idioma do
  sistema" (#46, #55, #58, #59).
- **Números no idioma da app.** Valores e tamanhos formatados segundo o idioma da interface, por exemplo
  "6,6 GB" em português e "6.6 GB" em inglês (#57).
- **Correção:** clicar numa notificação com a app fechada já não faz a app falhar ao arrancar (#60).
- **Política de privacidade** reescrita em en-US, pt-PT e pt-BR: o que fica no PC, o que o editor pode receber e
  os teus direitos (#65).

### Distribuição e pipeline (interno)

- **Privacidade da distribuição.** Os builds Release já não incluem caminhos da máquina de build (PDB,
  `CallerFilePath`, Source Link). Um gate fail-closed verifica binários e o MSIX antes de qualquer passo da Store
  (#44).
- **Piso de versão do pacote.** `release/min-package-version.txt` = 1.1.7.0; o pipeline recusa versões abaixo do
  piso ou com revisão diferente de zero (#49).
- **Endurecimento do pipeline de release.** Um push de tag já não cria uma GitHub Release; a submissão à Store
  verifica a proveniência do build e corre os gates de piso, identidade, privacidade e runtime; o estado da Store
  falha se o modo de publicação não for Manual; actions fixadas por SHA; CODEOWNERS (#50, #56, #66). Tags `v*`
  protegidas por rulesets (imutáveis; criação só por administradores).
- **Publicação pelo Partner Center.** A 1.1.7.0 foi submetida, certificada e publicada através do portal, com
  publicação manual (#67). Listagem da Store em en-US, pt-PT e pt-BR com 8 capturas por idioma (#54, #61, #64).
- **Testes.** Pacote validado numa máquina Windows 11 limpa antes da submissão, e a instalação a partir da Store
  verificada depois da publicação. Correções de testes instáveis (#68).
- Documentação de preparação da release, transição da Store e remoção do certificado de teste (#45).

> **Nota de versão.** Produto **1.1.7**, pacote **1.1.7.0** (revisão 0). `AssemblyVersion` mantém-se em
> 1.0.0.0. As versões de pacote 1.1.2.x–1.1.6.0 foram usadas apenas em QA local e nunca foram distribuídas.

## [1.1.1] — 2026-09-05

Correções do **widget do Windows 11** e da **área de notificação**; sem funcionalidades novas.

- O widget continua a receber leituras novas com a janela fechada.
- Ícone na área de notificação com o menu nativo do Windows, que abre completo em qualquer estado da janela.
- O aviso de primeiro fecho volta a aparecer quando deve.
- Encerramento previsível: **Sair do ServerAlyzer** termina o processo; com o segundo plano desativado, fechar a
  janela volta a ser uma saída completa.
- Sem janelas de consola.

Notas completas: [ServerAlyzer 1.1.1](https://github.com/pedroloyola/ServerMonitor/releases/tag/v1.1.1).

## [1.1.0] — 2026-08-31

Integração com os **Widgets do Windows 11**. A app continua local-first, sem conta e sem telemetria.

- **Widget oficial do Windows 11.** O ServerAlyzer passa a aparecer no painel de Widgets (Win + W), em
  três tamanhos — **pequeno**, **médio** e **grande** — com o veredito da frota, métricas por servidor
  (CPU, memória, disco), memória e disco em GB usados/totais, uptime e um resumo da frota.
- **Sempre honesto sobre a frescura dos dados.** Com a app fechada o widget mostra a última leitura
  conhecida e indica há quanto tempo foi feita, em vez de fingir dados atuais.
- **Clicar navega.** Clicar no cartão abre o painel; clicar numa linha abre o painel com esse servidor
  em destaque. A app abre sempre em modo normal e mantém-se numa única instância — sem segunda janela,
  segundo ícone na área de notificação ou segunda ligação aos servidores.
- **O widget não liga a nada.** Corre num processo separado que lê apenas um resumo local já
  sanitizado: identificadores opacos, nomes, estado de saúde e métricas. Sem SSH, sem rede, sem acesso
  a credenciais, e sem endereços, utilizadores ou chaves de host.
- Requer **Windows 11 22H2** ou mais recente para o widget. Em Windows 11 21H2 a aplicação instala e
  funciona normalmente; apenas o widget não é oferecido.

> **Nota de versão.** Produto e pacote convergem nesta versão: produto **1.1.0**, pacote da Store
> **1.1.0.0**. A Store reserva o quarto campo da versão (revisão), que se mantém a zero.

## [1.0.0] — 2026-08-28

Primeira versão estável pública. Foco em **empacotamento e distribuição**, sem novas funcionalidades de
monitorização:

- Empacotamento **MSIX single-project** para distribuição pela **Microsoft Store** (framework-dependent,
  x64, Windows 11).
- **Instância única**: um segundo arranque (ou clique numa notificação) reativa a janela existente em
  vez de abrir uma segunda cópia — protege um único tray, escritor de histórico e motor de monitorização.
- **Identidade de pacote neutra** e migração *backward-compatible* do armazenamento de credenciais: as
  credenciais criadas por versões anteriores continuam a funcionar e são migradas sem voltar a pedir a
  password.
- **Ícone oficial** integrado de forma coerente em todas as superfícies do Windows (Menu Iniciar, barra
  de tarefas, janela, Alt-Tab, área de notificação) a partir da identidade visual do ServerAlyzer.
- Ecrã **Sobre** com a versão real da aplicação.
- Documentação pública: README, privacidade, segurança, resolução de problemas.

> **Nota de versão.** A versão do produto é **1.0.0**. O pacote publicado na Microsoft Store apresenta a
> versão **1.0.1.0**: a Store reserva o quarto campo da versão (revisão) para uso próprio, obrigando-o a
> ser zero, pelo que o *build* do pacote foi incrementado para 1.0.1.0 antes da primeira publicação. É a
> mesma versão 1.0.0 do produto.

## Funcionalidades por grupo (0.1 – 0.11)

O produto foi construído de forma incremental. Resumo por área:

### Base e interface
- Aplicação desktop **WinUI 3** (MVVM + injeção de dependências), title bar própria, empty state.
- Design *glassmorphism* inspirado no macOS/Apple, Desktop Acrylic com fallback acessível.
- Temas Claro/Escuro/Sistema; idiomas **pt-BR** (padrão), **pt-PT**, **en-US**.

### Gestão de servidores e SSH seguro
- Adicionar, editar, ocultar, restaurar e remover servidores; validação de campos não sensíveis.
- Autenticação por password ou chave privada (passphrase opcional); segredos no Windows Credential
  Manager; apenas o **caminho** da chave é guardado.
- Confiança de host key por **fingerprint SHA-256**, sem aceitação automática; *mismatch* bloqueia.

### Métricas Linux e macOS
- Deteção de SO e recolha de CPU, memória, disco e uptime por comandos de leitura fechados.
- `desconhecido ≠ zero`: falhas de parsing preservam valor nulo, não zero.

### Monitorização automática
- Motor de monitorização em segundo plano com limites de concorrência, retries transitórios, estado de
  saúde por servidor e refresh manual com *single-flight*.

### Descoberta de rede
- Descoberta passiva `_ssh._tcp.local.` (mDNS/DNS-SD), sem varrer portas/subnets; deduplicação,
  *expiry*, e ignorar/repor persistente.

### System tray e notificações
- Ícone único na área de notificação (Abrir, Atualizar todos, Configurações, Sair); minimizar-para-tray.
- Notificações locais em transições reais de saúde, com deduplicação e *cooldown*; nomes sanitizados.

### Modo compacto
- Widget *glanceable* sempre-no-topo (mesma janela), com recuperação de posição multi-monitor/DPI.

### Histórico local e gráficos
- Histórico em **SQLite** local (retenção 30 dias) com gráficos temporais nativos de CPU/RAM/disco.

### Workloads (só-leitura)
- Containers **Docker** e serviços **systemd** (Linux) / **launchd** (macOS) em modo estritamente
  **só-leitura** — sem start/stop/restart/exec/sudo.

## Limitações conhecidas

- A observação de Docker requer que o utilizador SSH já tenha permissão de acesso ao Docker no servidor.
- `launchd` (macOS) reporta serviços a correr/parados; não distingue falhas reais de saídas de tarefas
  one-shot.
- A distribuição é, nesta fase, pela Microsoft Store; não há instalador assinado para download direto.
