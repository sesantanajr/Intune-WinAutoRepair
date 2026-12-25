[English](0001-csharp-or-rust.md) · **Português (Brasil)**

# 0001: Manter o agente em C#

- **Situação:** aceita
- **Data:** 2026-12-24, para a versão 1.2.0. Revista em 2026-12-25 com a versão pronta; a decisão continua valendo.

## Pergunta

A versão 1.2.0 é a maior atualização do WinAutoRepair até agora. Antes de escrevê-la, era preciso resolver uma questão: é melhor reescrever o agente em Rust ou mantê-lo em C# sobre o .NET Framework 4.8?

## Decisão

O agente continua em C# sobre o .NET Framework 4.8.

## Motivos

### O tempo não é gasto no agente

Um reparo é DISM, SFC e Limpeza de Disco. São programas do Windows, e eles levam o mesmo tempo seja qual for o programa que os inicia. Medido nas máquinas Windows da CI:

| O quê | Resultado |
|---|---|
| Auditoria de um dispositivo, 13 min 46 s | o DISM levou 12 min 5 s e o SFC 1 min 41 s |
| Reparo retomado depois de uma interrupção, x64, 6 min 2 s | o próprio agente usou 0,3 s de CPU |
| O mesmo no Windows 11 em Arm, que emula x64, 12 min 50 s | o próprio agente usou 1,3 s de CPU |
| Serviço em repouso (1.2.0) | no máximo 16 ms de CPU em um minuto, que é um tique do relógio; 16,9 MB de memória privada no x64, 40,3 MB no Arm |
| Serviço enquanto uma execução espera pelo usuário (1.2.0) | no máximo 16 ms de CPU em um minuto, no x64 e no Arm |
| Serviço depois de um reparo (1.2.0) | 22,6 MB de memória privada no x64, 41,4 MB no Arm |

Um serviço em Rust provavelmente precisaria de só alguns megabytes de memória (é uma estimativa, ele não foi construído). Essa economia, de uns 15 MB em um dispositivo x64 com Windows 11, é o único ganho de recursos que se pode esperar.

### Rust não teria evitado os defeitos encontrados

A revisão para a 1.2.0 encontrou defeitos em agendamentos e relógios, no texto do SFC em outros idiomas, nos checkpoints depois de uma reinicialização, nas aspas de uma linha de comando do DISM, em esperas e novas tentativas. Todos são enganos sobre como o Windows se comporta ou sobre as regras do agente. Os mesmos enganos podem ser escritos em Rust, e o compilador os aceita.

Rust é forte onde a memória é gerenciada à mão ou compartilhada entre threads. C# já é uma linguagem com segurança de memória, e o agente faz o trabalho em uma única thread. A parte arriscada são as chamadas à API do Windows, que também seriam código `unsafe` em Rust.

### O runtime já está no dispositivo

O .NET Framework 4.8 faz parte do Windows 11 e é atualizado pelo Windows Update. O agente não traz nenhum runtime, e seus dois arquivos juntos são pequenos. Um programa em Rust também não precisaria de runtime, mas leva as bibliotecas dentro do arquivo: uma correção de segurança em uma delas exigiria uma nova versão do agente.

### Reescrever é um risco para os dispositivos

- Os dispositivos da versão 1.1.0 com a autoatualização ligada instalam o que for publicado como a versão mais recente. Um serviço reescrito, que roda como SYSTEM e exclui arquivos, chegaria a todos de uma vez.
- Os testes de unidade chamam o código C# diretamente. Teriam de ser reescritos junto com o código que verificam, e nada provaria que as duas versões se comportam do mesmo jeito.
- As versões não são assinadas. Um programa nativo novo, que instala um serviço e exclui arquivos, tem mais chance de ser barrado pela verificação de reputação do antivírus do que o assembly que já está em uso.
- Os administradores que leem, verificam ou alteram o agente costumam conhecer melhor PowerShell e .NET do que Rust.

### A segunda análise, com a versão pronta

Antes da publicação, a pergunta foi feita mais uma vez, com a versão pronta nas máquinas da CI e com uma busca por qualquer coisa que um programa nativo faria melhor. Três coisas foram testadas e medidas.

- **Repouso.** O serviço usa no máximo um tique do relógio, 16 ms, de CPU em um minuto; ali não há mais o que ganhar. Outra configuração do coletor de lixo (`gcConcurrent` desligado) não fez diferença na memória, 17,8 contra 17,9 MB, e não foi adotada.
- **Depois de uma execução.** Liberar a memória de uma execução assim que ela termina foi testado. Depois de um reparo, o serviço ficou com 22,4 MB, contra 22,6 MB sem isso: o que sobra é código carregado, não lixo. Não foi adotado.
- **Arm.** O agente é um programa x64, a plataforma para a qual o projeto é feito. O Windows 11 em Arm emula x64, e ali o serviço precisa de cerca do dobro da memória e de várias vezes o tempo de CPU. Uma compilação de teste do agente para qualquer processador, com um manifesto que lista `arm64` como arquitetura suportada, rodou como processo nativo nos testes de ponta a ponta no Windows 11 em Arm: 16,8 MB em repouso, como no x64, em vez de 39,1 MB. Ou seja, o custo extra em Arm vem da emulação e não do C#, e uma compilação nativa continua possível sem reescrever. A versão 1.2.0 não a inclui.

O que o Rust ainda acrescentaria são uns 15 MB de memória por dispositivo. Do outro lado estão os riscos listados acima, que não mudaram. A decisão continua valendo.

## Opções

| | C#, .NET Framework 4.8 | Rust | C#, .NET 10 Native AOT |
|---|---|---|---|
| Velocidade de uma manutenção | a mesma | a mesma | a mesma |
| Runtime no dispositivo | parte do Windows 11 | nenhum | nenhum |
| Memória em repouso | 16,9 MB no x64 (medido) | alguns MB (estimativa) | menos que hoje (estimativa) |
| Segurança de memória | sim, exceto nas chamadas à API do Windows | sim, exceto nas chamadas à API do Windows | sim, exceto nas chamadas à API do Windows |
| Correções de segurança das bibliotecas | Windows Update | nova versão do agente | nova versão do agente |
| Código e testes existentes | continuam | reescritos | a maior parte continua, algumas partes mudam |
| Risco para os dispositivos em uso | baixo | alto | médio |

## Consequências

- O esforço da 1.2.0 foi para a correção dos defeitos e para as políticas novas.
- A biblioteca principal também é compilada para o .NET 10, e os testes de unidade rodam nos dois. Mudar mais tarde para um .NET atual continua possível sem reescrever.
- O agente mantém os limites do .NET Framework. O conhecido, caminhos com mais de 260 caracteres, foi resolvido na 1.2.0 com a listagem e a exclusão por handles do Windows.

## Quando rever esta decisão

- A Microsoft anuncia o fim do .NET Framework 4.8 no Windows.
- O agente passa a ter um trabalho próprio que exige muita CPU ou memória, em vez de iniciar programas do Windows.
- O agente precisa rodar onde o .NET Framework não existe, como no Windows PE.
