# ADR-035 — Ações remotas iniciadas pelo utilizador

Estado: **aceite**. Acrescenta um ponto de extensão genérico para módulos compostos: uma ação remota é um script
constante, com um payload constante opcional, que corre num servidor **só quando o utilizador a pede com um clique**.
A build de origem não regista nenhuma ação, por isso o comportamento, a interface e os comandos enviados ficam
exatamente como antes. Constrói sobre o transporte SSH e a confiança no host (ADR-006), o motor de monitorização
(ADR-011) e as sondas e leituras registadas (ADR-027).

## Contexto

A monitorização é só de leitura (ADR-016) e continua a sê-lo: nem o ciclo de recolha, nem as sondas, nem as leituras
registadas alteram nada num servidor. Um módulo composto pode, no entanto, precisar de pôr um ficheiro conhecido num
servidor quando o utilizador o pede (por exemplo, instalar ou remover um componente próprio na pasta do utilizador).
Sem um caminho próprio, esse módulo teria de abrir a sua sessão SSH, com a sua confiança no host e as suas credenciais.
Este ADR dá-lhe um caminho estreito, pela mesma sessão autenticada e pela mesma confiança no host que a monitorização.

## Decisão

### 1. Registo (`IRemoteAction`, `RemoteActionRegistry`)

- Uma ação é código compilado e registado na composição: id, um sistema operativo (Linux ou macOS), um script
  constante, um payload constante (pode ser vazio), um limite de output e um timeout. Tudo é lido **uma vez** no
  arranque e guardado; o payload é copiado. Não há forma de registar uma ação depois.
- Regras do script: **uma só linha**, não vazia, até 8 KiB (8192 caracteres), sem nenhum carácter de controlo nem
  separador Unicode, sem aspa simples (`'`), sem barra invertida (`\`) e sem ponto de exclamação (`!`). Os comandos
  juntam-se com `;` ou `&&`.
- Limites (`RemoteActionLimits`): payload até 4 MiB, output até 64 KiB, timeout até 120 s.
- Uma ação inválida ou com um id repetido fica de fora, e o arranque regista um aviso por cada uma ("A remote action
  was left out: …"), só com a posição e o motivo, nunca com o script nem o payload.

### 2. Invocação (`sh -c '<script>'`, payload no stdin)

- Cada ação corre como **um único exec** de `sh -c '<script>'`. O stdin leva **só o payload**, e depois fim de
  ficheiro (também quando o payload é vazio). Nenhuma shell lê o script do stdin, por isso um `cat` do script recebe
  exatamente os bytes do payload.
- **Porque não `sh -s`** (o dialeto das sondas): com o script e o payload no mesmo stdin, o dash (o `/bin/sh` do
  Debian, do Ubuntu e do Raspberry Pi OS) lê à frente em blocos e parte do payload perde-se.
- **Porque estas regras de script.** O comando passa primeiro pela shell de login do utilizador. Sem `'`, o script é
  uma única palavra literal entre aspas simples. Sem `\`, porque o fish interpreta `\\` e `\'` dentro de aspas
  simples. Numa só linha, porque o csh e o tcsh recusam uma quebra de linha dentro de aspas simples e depois correm as
  linhas seguintes eles próprios. Sem `!`, para que nenhuma expansão de histórico o toque.
- `tests/shell/remote-action-payload.sh` corre o comando como o sshd o corre (`<shell de login> -c '<comando>'`), com
  payloads de 0 B, 1 B, 1000 B e 4 MiB, e confere o hash do que o script recebeu. Passou com dash, bash, busybox ash,
  zsh, ksh, mksh, posh, yash, fish, tcsh e csh.
- A sessão só aceita, no caminho de leitura, o comando constante das sondas (`sh -s`) ou um comando que seja
  exatamente `sh -c '<script>'` com um script que cumpra estas regras. Qualquer outro texto é recusado antes de o
  comando ser criado.

### 3. Gesto do utilizador (`RemoteActionGestures`)

- Uma ação só corre com um **gesto**: um objeto de uso único que `RemoteActionGestures.Issue(servidor, ação)` emite no
  handler de um clique. Vale para esse servidor e essa ação, durante 10 s, uma vez, e só no emissor que o criou.
- O ciclo de monitorização e cada lote de sondas correm marcados como trabalho em segundo plano
  (`RemoteActionContext.EnterBackground`, que segue o fluxo assíncrono e o trabalho que ele lança). Daí, emitir um
  gesto lança uma exceção, e pedir uma ação é recusado **mesmo com um gesto válido**.
- O gesto é gasto logo na primeira verificação, seja qual for o destino do pedido. Um gesto apresentado para outro
  servidor ou outra ação também é gasto.

### 4. Execução (`IRemoteActionRunner`)

- **Verificações antes de qualquer trabalho SSH**, por esta ordem; a primeira que falha recusa a ação:
  1. o pedido não vem de trabalho em segundo plano;
  2. o gesto é válido (e fica gasto);
  3. o id está registado;
  4. o servidor existe, é monitorizado e tem credencial;
  5. o sistema operativo do servidor é o da ação (um servidor `Auto` usa o do último snapshot de serviços: systemd é
     Linux, launchd é macOS; sem snapshot, é recusado);
  6. não há outra ação a correr nesse servidor.
- **Sessão.** Cada ação abre a sua própria sessão pelo caminho de sempre: a chave do host tem de estar já confiada e
  igual (ADR-006), e não há confiança no primeiro uso. Uma chave desconhecida ou diferente devolve `HostKeyUnknown` ou
  `HostKeyMismatch` sem correr nada. Tem 15 s para ligar, mais o timeout da ação. A credencial é libertada no mesmo
  `finally` de sempre.
- **Resultado** (`RemoteActionOutcome`): `Completed` (com o código de saída e o output), `Refused` (com o motivo),
  `OutputExceededLimit`, `TimedOut` ou `Failed` (com o erro de ligação, se houver). O output só volta a quem pediu a
  ação. O `ToString` do resultado, do exec e do registo nunca inclui o script, o payload nem o output, e nada no
  caminho de uma ação os escreve no log.

## Consequências

- A build de origem continua a não alterar nada nos servidores: não regista nenhuma ação, e sem ações registadas o
  executor recusa todos os pedidos com `UnknownAction` antes de qualquer trabalho SSH.
- Uma build que registe ações passa a poder escrever nos servidores, mas só com o clique do utilizador, um servidor de
  cada vez, pela confiança no host que o utilizador já aprovou, e com scripts e payloads fixos na compilação. Nenhum
  texto do utilizador, configuração ou host entra num script.
- Nada sai do computador do utilizador além da própria sessão SSH ao servidor que ele escolheu.
- Scripts de várias linhas não são possíveis. Um módulo que precise de mais lógica junta comandos com `;` e `&&`, ou
  envia-a no payload.

## Alternativas rejeitadas

- **`sh -s` com o script e o payload no mesmo stdin.** Perde parte do payload no dash.
- **Scripts de várias linhas.** Falham no csh e no tcsh de uma forma que corre parte do script na shell errada.
- **Confiança no primeiro uso para ações.** Uma ação escreve no servidor; tem de exigir a mesma confiança explícita
  que a monitorização.
- **Ações pedidas pelo ciclo de monitorização.** Uma ação só corre porque o utilizador a pediu; o segundo plano nunca
  as inicia.
