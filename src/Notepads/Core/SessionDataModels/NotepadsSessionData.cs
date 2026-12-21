// ---------------------------------------------------------------------------------------------
//  Copyright (c) 2019-2024, Jiaqi (0x7c13) Liu. All rights reserved.
//  See LICENSE file in the project root for license information.
// ---------------------------------------------------------------------------------------------

namespace Notepads.Core.SessionDataModels
{
    using System;
    using System.Collections.Generic;

    // Representa o estado global de uma sessão do Notepads no formato da versão 1.
    // SessionManager serializa este objeto como JSON ao salvar a sessão e o recria
    // por desserialização ao iniciar o aplicativo. Esta classe apenas descreve os
    // dados; ela não executa a leitura nem a gravação em disco.
    // "internal" limita o uso ao próprio assembly e "sealed" impede herança.
    internal sealed class NotepadsSessionDataV1
    {
        // Identifica a versão do formato dos dados. O SessionManager consulta este
        // valor antes de desserializar, permitindo tratar formatos futuros de modo
        // diferente sem interpretar dados incompatíveis como se fossem da versão 1.
        public int Version { get; set; } = 1;

        // Guarda o identificador único (Guid) da aba selecionada. Na restauração,
        // esse valor permite reabrir todas as abas e ativar a que estava em foco.
        public Guid SelectedTextEditor { get; set; }

        // Guarda a posição horizontal da faixa de abas para restaurar a mesma área
        // visível quando existem mais abas do que o espaço disponível na janela.
        public double TabScrollViewerHorizontalOffset { get; set; } = 0;

        // Contém os dados individuais dos editores/abas, mantendo a ordem da sessão.
        // A lista já nasce vazia para que o SessionManager possa adicionar itens sem
        // precisar verificar ou inicializar uma referência nula.
        public List<TextEditorSessionDataV1> TextEditors { get; set; } = new List<TextEditorSessionDataV1>();
    }

    /// <summary>
    /// Version 2 keeps the open window state and notes deliberately closed with
    /// "Keep" in the same durable index. Keeping both collections in one file
    /// prevents the backup cleanup from mistaking a kept note for an orphan.
    /// </summary>
    internal sealed class NotepadsSessionDataV2
    {
        public int Version { get; set; } = 2;

        public long Revision { get; set; }

        public DateTimeOffset SavedAtUtc { get; set; }

        public Guid SelectedTextEditor { get; set; }

        public double TabScrollViewerHorizontalOffset { get; set; }

        public List<TextEditorSessionDataV1> TextEditors { get; set; } = new List<TextEditorSessionDataV1>();

        public List<ArchivedTextEditorSessionDataV2> ArchivedTextEditors { get; set; } = new List<ArchivedTextEditorSessionDataV2>();
    }

    internal sealed class ArchivedTextEditorSessionDataV2
    {
        public DateTimeOffset ArchivedAtUtc { get; set; }

        public TextEditorSessionDataV1 TextEditor { get; set; }
    }

    internal sealed class ArchivedNoteInfo
    {
        public Guid Id { get; set; }

        public string DisplayName { get; set; }

        public DateTimeOffset ArchivedAtUtc { get; set; }
    }
}
