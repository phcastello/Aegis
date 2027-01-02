<!-- Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved. -->

# Como o detector da palavra de ativação chega ao aparelho

O detector é privado. Por isso ele **não** fica no repositório (que é público),
nos instaladores nem na release. Ele mora no servidor privado e o aplicativo o busca quando precisa.

## O que o proprietário vê

- **Aparelho pareado, sem detector:** o botão **Escutar “Aegis”** já pode ser ligado. Ao ligar, o aplicativo
  mostra "Baixando o detector do seu servidor...", baixa, confere e instala. Depois a escuta liga pelo caminho
  de sempre. A linha **Modelo** diz "Vem do seu servidor ao ligar a escuta" e mantém **Importar arquivo**.
- **Aparelho não pareado:** no Windows e no Fedora o botão fica desligado (no celular, tocar nele só mostra como parear) e a linha **Modelo** explica que parear o aparelho
  (Configurações → Dispositivos) traz o detector. Importar o arquivo continua funcionando.
- **Sem conexão, detector ausente no servidor ou arquivo diferente do esperado:** uma mensagem curta, a escuta
  continua desligada e o detector já instalado não é tocado. Não há nova tentativa sozinha.
- **Aparelho que já tem o detector:** nada muda. Nunca baixa em segundo plano, só quando ele liga a escuta.

## Contrato

- `GET /api/nodes/wake-model`, com a mesma credencial do aparelho usada nos endpoints de amostras. Nunca anônimo.
- 200: o ZIP original (`application/zip`). 404 com o código `wake_model_missing` quando o servidor não tem o arquivo.
  No servidor o arquivo fica em `model/aegis-open-v2.zip`, dentro do volume das amostras. Limite de 4 MiB.
- O aplicativo sempre confere o SHA-256 fixado no código (o mesmo da importação manual), grava de forma atômica
  e descarta o que veio incompleto.
- O estado nativo informa `modelSource` (`installed`, `server` ou `unpaired`) e `modelDownloading`. Valores
  ausentes significam o comportamento antigo.

## O que foi provado e o que não foi

Provado: a tela (navegador de teste com o estado nativo simulado) e os testes do cliente HTTP. Não provado:
o download de ponta a ponta contra o servidor real e a instalação no Windows, que só se comprova no aparelho.
