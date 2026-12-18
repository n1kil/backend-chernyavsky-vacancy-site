function getToken() {
  return localStorage.getItem('token');
}

function authHeaders() {
  const t = getToken();
  return t ? { 'Authorization': 'Bearer ' + t } : {};
}

async function api(path, options = {}) {
  const res = await fetch(path, {
    ...options,
    headers: {
      'Content-Type': 'application/json',
      ...authHeaders(),
      ...(options.headers || {})
    }
  });
  if (res.status === 204) return null;
  const data = await res.json().catch(() => null);
  if (!res.ok) {
    throw new Error(data?.error || `Ошибка ${res.status}`);
  }
  return data;
}

function showMessage(text) {
  document.getElementById('message').textContent = text;
}

async function refreshAuth() {
  let me = null;
  if (getToken()) {
    try {
      me = await api('/auth/me');
    } catch {
      localStorage.removeItem('token');
    }
  }

  document.getElementById('whoami').textContent = me ? me.login : '';
  document.getElementById('create-form').hidden = !me;
  document.getElementById('login-form').hidden = !!me;
  document.getElementById('logout-btn').hidden = !me;
}

function openEdit(v) {
  document.getElementById('edit-id').value = v.id;
  document.getElementById('edit-position').value = v.position;
  document.getElementById('edit-company').value = v.company;
  document.getElementById('edit-salary').value = v.salary;
  document.getElementById('edit-isOpen').checked = v.isOpen;
  document.getElementById('edit-form').hidden = false;
}

async function loadVacancies() {
  try {
    const list = await api('/api/vacancies');
    const ul = document.getElementById('vacancies');
    ul.replaceChildren();

    for (const v of list) {
      const li = document.createElement('li');

      const span = document.createElement('span');
      span.textContent = `${v.position} — ${v.company} (${v.salary})`;
      li.appendChild(span);

      const link = document.createElement('a');
      link.href = `/vacancy.html?id=${encodeURIComponent(v.id)}`;
      link.textContent = 'Открыть';
      li.appendChild(link);

      const edit = document.createElement('button');
      edit.className = 'edit-btn';
      edit.textContent = 'Редактировать';
      edit.hidden = !getToken();
      edit.addEventListener('click', () => openEdit(v));
      li.appendChild(edit);

      const del = document.createElement('button');
      del.className = 'delete-btn';
      del.textContent = 'Удалить';
      del.hidden = !getToken();
      del.addEventListener('click', async () => {
        try {
          await api(`/api/vacancies/${v.id}`, { method: 'DELETE' });
          await loadVacancies();
        } catch (e) {
          showMessage(e.message);
        }
      });
      li.appendChild(del);

      ul.appendChild(li);
    }
  } catch (e) {
    showMessage(e.message);
  }
}

const es = new EventSource('/api/events');
es.onmessage = () => { loadVacancies(); };

document.getElementById('login-form').addEventListener('submit', async (e) => {
  e.preventDefault();
  try {
    const data = await api('/auth/login', {
      method: 'POST',
      body: JSON.stringify({
        login: document.getElementById('login-username').value,
        password: document.getElementById('login-password').value
      })
    });
    localStorage.setItem('token', data.access_token);
    showMessage('');
    await refreshAuth();
    await loadVacancies();
  } catch (err) {
    showMessage(err.message);
  }
});

document.getElementById('logout-btn').addEventListener('click', async () => {
  localStorage.removeItem('token');
  showMessage('');
  await refreshAuth();
  await loadVacancies();
});

document.getElementById('create-form').addEventListener('submit', async (e) => {
  e.preventDefault();
  try {
    await api('/api/vacancies', {
      method: 'POST',
      body: JSON.stringify({
        position: document.getElementById('position').value,
        company: document.getElementById('company').value,
        salary: Number(document.getElementById('salary').value),
        isOpen: document.getElementById('isOpen').checked
      })
    });
    e.target.reset();
    showMessage('');
    await loadVacancies();
  } catch (err) {
    showMessage(err.message);
  }
});

document.getElementById('edit-cancel').addEventListener('click', () => {
  document.getElementById('edit-form').hidden = true;
});

document.getElementById('edit-form').addEventListener('submit', async (e) => {
  e.preventDefault();
  const id = document.getElementById('edit-id').value;
  try {
    await api(`/api/vacancies/${id}`, {
      method: 'PATCH',
      body: JSON.stringify({
        position: document.getElementById('edit-position').value,
        company: document.getElementById('edit-company').value,
        salary: Number(document.getElementById('edit-salary').value),
        isOpen: document.getElementById('edit-isOpen').checked
      })
    });
    document.getElementById('edit-form').hidden = true;
    showMessage('');
    await loadVacancies();
  } catch (err) {
    showMessage(err.message);
  }
});

refreshAuth();
loadVacancies();