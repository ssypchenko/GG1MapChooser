export const gunGameBlockNames = new Map([
    ['gg_warmup', 'Warm-up'], ['gg_leader', 'Leader'], ['gg_feed', 'Event feed'],
    ['gg_warning', 'Warning'], ['gg_reply', 'Command reply'], ['gg_progress', 'Progress'],
    ['gg_top', 'Top players'], ['gg_result', 'Match result'],
]);

export function gunGameExamples() {
    const examples = new Map(Object.entries({
        gg_warmup_label: 'Warm-up', gg_warmup_time: '0:24',
        gg_leader_text: 'Morgan took the lead',
        gg_feed_text_0: 'Morgan reached level 8',
        gg_feed_text_1: 'Riley levelled up with the knife',
        gg_feed_text_2: 'Alex joined the match',
        gg_warning_text: 'You cannot change teams yet.',
        gg_reply_text: 'Your rank is 4th', gg_reply_detail: '12 wins in GunGame',
        gg_progress_extra: 'Get two eliminations',
        gg_progress_zeus: '',
        gg_progress_frags: '0/4', gg_progress_level: '7', gg_progress_total: '/18',
        gg_progress_lead_label: 'Leader', gg_progress_lead_name: 'Morgan', gg_progress_lead_level: '8',
        gg_top_title: 'GunGame top players', gg_top_status: '',
        gg_result_label: 'Match winner', gg_result_winner: 'Morgan of the North',
        gg_result_target: 'Final elimination: Riley',
    }));
    const players = ['Morgan', 'Riley', 'Alex', 'Sam', 'Charlie', 'Jordan', 'Taylor',
        'Robin', 'Jamie', 'Casey', 'Sky', 'Bailey', 'Drew', 'Sasha',
        'Ellis', 'Finley', 'Reese', 'Cameron', 'Avery', 'Charlie from the North'];
    for (const [index, name] of players.entries()) {
        examples.set('gg_top_player_' + index, name);
        examples.set('gg_top_place_' + index, String(index + 1));
        examples.set('gg_top_wins_' + index, String(35 - index * 2));
    }
    for (const column of [0, 1]) {
        examples.set('gg_top_player_label_' + column, 'Player');
        examples.set('gg_top_wins_label_' + column, 'Wins');
    }
    return examples;
}

export function gunGameClasses(node, values, progress, revealed) {
    const classes = new Set((node.getAttribute('class') ?? '').split(/\s+/).filter(Boolean));
    const id = node.getAttribute('id') ?? '';
    if (classes.has('gg-empty')) {
        const row = id.match(/^gg_(feed|top)_row_(\d+)$/);
        const column = id.match(/^gg_top_column_(\d+)$/);
        const valueKey = row ?
            (row[1] === 'feed' ? 'gg_feed_text_' : 'gg_top_player_') + row[2] :
            id === 'gg_progress_shield' ? 'gg_progress_frags' : id;
        const filled = column ? Array.from({ length: 10 }, (_, index) =>
            values.get('gg_top_player_' + (Number(column[1]) * 10 + index))).some(Boolean) : values.get(valueKey);
        if (revealed || filled) classes.delete('gg-empty');
    }
    if (revealed && classes.delete('gg-hidden')) classes.add('gg-show');
    if (id === 'gg_progress_fill') {
        for (const name of classes) {
            if (/^gg-step-\d+$/.test(name)) classes.delete(name);
        }
        classes.add('gg-step-' + progress);
    }
    return [...classes].join(' ');
}
