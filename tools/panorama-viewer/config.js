const modes = ['panorama', 'wasd', 'chat', 'both'];
// Browser equivalents for the keyboard buttons accepted by WASDMenu.ButtonMapping.
export const keyCodes = {
    W: 'KeyW', A: 'KeyA', S: 'KeyS', D: 'KeyD', E: 'KeyE', R: 'KeyR', F: 'KeyF',
    Space: 'Space', Left: 'ArrowLeft', Right: 'ArrowRight', Shift: 'ShiftLeft', Tab: 'Tab',
};
export const actions = { ScrollUp: 'up', ScrollDown: 'down', Choose: 'select', Back: 'back', Exit: 'close' };
const cs2OnlyKeys = ['Alt1', 'Alt2', 'Attack', 'Attack2', 'Attack3', 'Bullrush', 'Cancel', 'Duck',
    'Grenade1', 'Grenade2', 'Run', 'Walk', 'Weapon1', 'Weapon2', 'Zoom'];

const fields = {
    MenuSettings: {
        MapChooserAdminMenu: ['!maps menu', 'panorama', modes.slice(0, 2)],
        PanoramaControlMode: ['Panorama controls', 'wasd', ['wasd', 'mouse', 'both']],
        ScrollUp: ['Up', 'W', Object.keys(keyCodes)],
        ScrollDown: ['Down', 'S', Object.keys(keyCodes)],
        Choose: ['Select', 'E', Object.keys(keyCodes)],
        Back: ['Back', 'A', Object.keys(keyCodes)],
        Exit: ['Close', 'R', Object.keys(keyCodes)],
        DisplayVotesCount: ['Show vote counts', true],
        ShowMapThumbnails: ['Show map thumbnails', false],
    },
    VoteSettings: {
        NominationsMenuMode: ['!nominate menu', 'panorama', modes],
        EndMapVoteMenuMode: ['!rtv vote menu', 'panorama', modes],
        AllowNominate: ['Allow nominations', true],
        MapsInVote: ['Maps per vote', 5],
        VotingTime: ['Duration (seconds)', 25],
        IncludeNoVote: ['Include No Vote', false],
        ExtendMapInVote: ['Include Extend Map', false],
        EndMapVoteKeepPanorama: ['Keep menu open after voting', false],
    },
    RTVSettings: {
        AllowRTV: ['Allow RTV', true],
    },
};

function object(value) {
    return value && typeof value === 'object' && !Array.isArray(value);
}

export function configure(form) {
    let base = {};
    const controls = {};
    const menuColumn = form.querySelector('[data-config-column="menu"]');
    const filesColumn = form.querySelector('[data-config-column="files"]');
    for (const [section, properties] of Object.entries(fields)) {
        const group = document.createElement('fieldset');
        group.dataset.configSection = section;
        const legend = document.createElement('legend');
        legend.textContent = section;
        group.append(legend);
        controls[section] = {};
        for (const [name, [title, initial, options]] of Object.entries(properties)) {
            const label = document.createElement('label');
            const input = document.createElement(options ? 'select' : 'input');
            if (options) {
                input.replaceChildren(...options.map(value => new Option(value)));
                input.value = initial;
            } else if (typeof initial === 'boolean') {
                input.type = 'checkbox';
                input.checked = initial;
                label.className = 'check';
            } else {
                input.type = 'number';
                input.min = '1';
                input.max = '2147483647';
                input.required = true;
                input.value = initial;
            }
            label.append(input.type === 'checkbox' ? input : title,
                input.type === 'checkbox' ? title : input);
            group.append(label);
            controls[section][name] = input;
        }
        if (section === 'RTVSettings') filesColumn.firstElementChild.after(group);
        else (section === 'MenuSettings' ? menuColumn : filesColumn).append(group);
    }

    return {
        read() {
            const result = { ...base };
            for (const [section, inputs] of Object.entries(controls)) {
                result[section] = { ...base[section] };
                for (const [name, input] of Object.entries(inputs)) {
                    result[section][name] = input.type === 'checkbox' ? input.checked :
                        input.type === 'number' ? input.valueAsNumber : input.value;
                }
            }
            return result;
        },
        import(data) {
            if (!object(data) || !Object.keys(fields).some(section => Object.hasOwn(data, section))) {
                throw new Error('Choose a GG1MapChooser.json plugin configuration file.');
            }
            const changes = [];
            for (const [section, properties] of Object.entries(fields)) {
                if (Object.hasOwn(data, section) && !object(data[section])) {
                    throw new Error(section + ' must be an object.');
                }
                for (const [name, [, initial, options]] of Object.entries(properties)) {
                    let value = data[section]?.[name] ?? (options === modes || name === 'MapChooserAdminMenu' ? 'wasd' : initial);
                    if (options && !Object.hasOwn(actions, name)) {
                        value = String(value).trim().toLowerCase();
                        if (value === 'chatmenu') value = 'chat';
                    }
                    if (options && Object.hasOwn(actions, name) && cs2OnlyKeys.includes(value)) {
                        changes.push([controls[section][name], value, true]);
                    } else if (options ? !options.includes(value) : typeof value !== typeof initial ||
                        (typeof initial === 'number' && (!Number.isInteger(value) || value < 1 || value > 2147483647))) {
                        throw new Error('Invalid value for ' + section + '.' + name);
                    } else {
                        changes.push([controls[section][name], value, false]);
                    }
                }
            }
            base = data;
            for (const [input, value, extra] of changes) {
                if (extra && !Array.from(input.options).some(option => option.value === value)) {
                    input.add(new Option(value + ' (CS2)', value));
                }
                if (input.type === 'checkbox') input.checked = value;
                else input.value = value;
            }
        },
    };
}

export function readMapPools(data) {
    if (!object(data)) throw new Error('GGMCmaps.json must contain an object.');
    const first = Object.values(data)[0];
    const mapFields = ['ws', 'mapid', 'display', 'minplayers', 'maxplayers', 'weight'];
    const pools = object(first) && mapFields.some(key => Object.hasOwn(first, key)) ? { default: data } : data;
    const entries = Object.entries(pools).filter(([, pool]) => object(pool) && Object.keys(pool).length);
    if (!entries.length || entries.some(([, pool]) => Object.values(pool).some(map => !object(map)))) {
        throw new Error('GGMCmaps.json has no valid map pools.');
    }
    return new Map(entries.map(([name, pool]) => [name, Object.entries(pool)
        .map(([key, map]) => typeof map.display === 'string' && map.display.trim() ? map.display : key)]));
}
